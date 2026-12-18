using NakedStack.Api.Data;
using NakedStack.Contracts.Ai;
using NakedStack.Contracts.Pages;

namespace NakedStack.Api.Ai;

/// <summary>Costruisce l'anteprima delle modifiche proposte dall'AI sulla pagina.</summary>
public static class AiPreviewBuilder
{
    /// <summary>
    /// Anteprima pronta alla UI: la pagina completa come sara dopo l'apply, con ogni blocco
    /// marcato come invariato, aggiunto o modificato. Le aggiunte possono stare in qualsiasi punto.
    /// </summary>
    public static AiPreview? Build(List<Block> existingBlocks, List<AiBlockOp> ops, string action, string? pageTitle)
    {
        if (ops.Count == 0 || !ops.Any(op => op.Blocks.Count > 0)) return null;

        var result = new List<AiPreviewBlock>();
        if (action != AiActions.Generate)
        {
            foreach (var block in existingBlocks.OrderBy(b => b.Position))
            {
                result.Add(new AiPreviewBlock
                {
                    Id = block.Id,
                    Type = block.Type,
                    Content = block.Content,
                    Text = block.Text,
                    Change = AiPreviewChanges.Unchanged,
                });
            }
        }

        foreach (var op in ops)
        {
            if (op.Blocks is null || op.Blocks.Count == 0) continue;

            if (op.Type == AiBlockOpTypes.ReplaceAll)
            {
                foreach (var existing in result)
                {
                    existing.Change = AiPreviewChanges.Removed;
                }
                result.AddRange(op.Blocks.Select(ToAdded));
                continue;
            }

            if (op.Type == AiBlockOpTypes.UpdateBlock)
            {
                var index = result.FindIndex(b => b.Id == op.BlockId);
                if (index < 0) continue;
                var current = result[index];
                var draft = op.Blocks[0];
                var merged = BlocksRepository.MergeContent(current.Content, BlocksRepository.NormalizeDraft(draft));
                result[index] = new AiPreviewBlock
                {
                    Id = current.Id,
                    Type = current.Type,
                    Content = merged,
                    Text = BlockText(merged),
                    Change = AiPreviewChanges.Modified,
                    OldContent = current.Content,
                    OldText = current.Text,
                };
                continue;
            }

            if (op.Type == AiBlockOpTypes.InsertAfter && op.AfterId is not null)
            {
                var index = result.FindIndex(b => b.Id == op.AfterId);
                if (index >= 0)
                {
                    result.InsertRange(index + 1, op.Blocks.Select(ToAdded));
                    continue;
                }
            }

            result.AddRange(op.Blocks.Select(ToAdded));
        }

        return new AiPreview
        {
            Action = action,
            Title = action == AiActions.Generate ? pageTitle : null,
            Blocks = result,
        };
    }

    private static AiPreviewBlock ToAdded(BlockDraft draft)
    {
        var content = BlocksRepository.NormalizeDraft(draft);
        return new AiPreviewBlock
        {
            Id = null,
            Type = draft.Type,
            Content = content,
            Text = BlockText(content),
            Change = AiPreviewChanges.Added,
        };
    }

    private static string BlockText(BlockContent content)
        => content.Table is { Count: > 0 }
            ? string.Join(" ", content.Table.SelectMany(row => row))
            : string.Concat(content.RichText?.Select(s => s.Text) ?? Enumerable.Empty<string>());
}
