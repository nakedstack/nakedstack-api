using NakedStack.Api.Ai;
using NakedStack.Contracts.Ai;

namespace NakedStack.Api.Agents;

/// <summary>
/// Crea la pagina appena il titolo generato dall'AI e disponibile, emette page_created
/// e bufferizza gli eventi dei blocchi finche la pagina non esiste.
/// </summary>
internal sealed class PageCreationStream
{
    private readonly AgentContext _context;
    private readonly Func<string, Task<string>> _createPage;
    private readonly List<BlockStreamEvent> _buffer = new();
    private readonly object _lock = new();
    private Task<string>? _createTask;
    private string? _pageId;

    public PageCreationStream(AgentContext context, Func<string, Task<string>> createPage)
    {
        _context = context;
        _createPage = createPage;
    }

    public BlockStreamParser CreateParser(bool streamReply = false)
    {
        return new BlockStreamParser(evt =>
        {
            if (evt.Kind == BlockStreamKinds.Reply)
            {
                if (streamReply && !string.IsNullOrEmpty(evt.Delta)) _context.OnToken?.Invoke(evt.Delta);
                return;
            }
            if (evt.Kind == BlockStreamKinds.PageTitle)
            {
                // Il titolo completo arriva con page_created.
                return;
            }
            if (evt.Kind == BlockStreamKinds.PageTitleEnd)
            {
                StartPageCreation(evt.Delta ?? string.Empty);
                return;
            }

            lock (_lock)
            {
                if (_pageId is null)
                {
                    _buffer.Add(evt);
                    return;
                }
                evt.PageId = _pageId;
                _context.OnBlockStream?.Invoke(evt);
            }
        });
    }

    private void StartPageCreation(string title)
    {
        if (_createTask is not null) return;
        _createTask = CreateAndEmitAsync(title);
    }

    private async Task<string> CreateAndEmitAsync(string title)
    {
        var pageId = await _createPage(title);
        lock (_lock)
        {
            _pageId = pageId;
            _context.OnBlockStream?.Invoke(new BlockStreamEvent
            {
                Kind = BlockStreamKinds.PageCreated,
                PageId = pageId,
                Title = title,
                Action = AiActions.Generate,
            });
            foreach (var buffered in _buffer)
            {
                buffered.PageId = pageId;
                _context.OnBlockStream?.Invoke(buffered);
            }
            _buffer.Clear();
        }
        return pageId;
    }

    public async Task<string?> CompleteAsync()
    {
        if (_createTask is null) return null;
        return await _createTask;
    }
}
