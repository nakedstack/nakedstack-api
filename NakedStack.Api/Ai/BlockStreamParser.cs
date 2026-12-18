using System.Globalization;
using System.Text;
using NakedStack.Contracts.Ai;

namespace NakedStack.Api.Ai;

/// <summary>
/// Interpreta in modo incrementale il JSON generato dall'AI per i blocchi di pagina
/// ed emette eventi di streaming per reply, titolo, testo dei blocchi e celle delle tabelle.
/// </summary>
public sealed class BlockStreamParser
{
    private enum ParseState
    {
        BeforeRoot,
        ExpectValue,
        ExpectKeyOrEnd,
        ExpectColon,
        ExpectCommaOrEnd,
        InString,
        InLiteral,
        Done,
    }

    private enum StringTarget
    {
        None,
        Reply,
        PageTitle,
        Inline,
        OpType,
        AfterId,
        BlockId,
        BlockType,
        BlockText,
        TableCell,
    }

    private sealed class Frame
    {
        public bool IsObject;
        public string? Key;
        public int Index;
    }

    private sealed class OpInfo
    {
        public string? Type;
        public string? AfterId;
        public string? BlockId;
    }

    private readonly Action<BlockStreamEvent> _onEvent;
    private readonly Stack<Frame> _frames = new();
    private readonly Dictionary<int, OpInfo> _ops = new();
    private readonly StringBuilder _keyBuffer = new();
    private readonly StringBuilder _valueBuffer = new();
    private readonly StringBuilder _deltaBuffer = new();
    private readonly StringBuilder _unicodeBuffer = new();

    private ParseState _state = ParseState.BeforeRoot;
    private bool _stringIsKey;
    private bool _escape;
    private int _unicodeRemaining;
    private StringTarget _target = StringTarget.None;
    private int _activeOpIndex = -1;
    private int _activeBlockIndex = -1;
    private int _activeRow = -1;
    private int _activeCol = -1;

    public BlockStreamParser(Action<BlockStreamEvent> onEvent)
    {
        _onEvent = onEvent;
    }

    /// <summary>Elabora un frammento del JSON in arrivo dal modello.</summary>
    public void Push(string chunk)
    {
        if (string.IsNullOrEmpty(chunk) || _state == ParseState.Done) return;

        for (var i = 0; i < chunk.Length; i++)
        {
            var c = chunk[i];

            if (_state == ParseState.InString)
            {
                ProcessStringChar(c);
                continue;
            }

            if (_state == ParseState.InLiteral)
            {
                if (c == ',' || c == '}' || c == ']' || char.IsWhiteSpace(c))
                {
                    _state = ParseState.ExpectCommaOrEnd;
                    if (char.IsWhiteSpace(c)) continue;
                    // Riprocessa il delimitatore nello stato ExpectCommaOrEnd.
                    i--;
                    continue;
                }
                continue;
            }

            if (char.IsWhiteSpace(c)) continue;

            switch (_state)
            {
                case ParseState.BeforeRoot:
                    if (c == '{' || c == '[')
                    {
                        PushFrame(c == '{');
                        _state = c == '{' ? ParseState.ExpectKeyOrEnd : ParseState.ExpectValue;
                    }
                    break;

                case ParseState.ExpectValue:
                    if (c == '{')
                    {
                        PushFrame(true);
                        _state = ParseState.ExpectKeyOrEnd;
                    }
                    else if (c == '[')
                    {
                        PushFrame(false);
                        _state = ParseState.ExpectValue;
                    }
                    else if (c == ']')
                    {
                        PopFrame();
                    }
                    else if (c == '"')
                    {
                        StartString(isKey: false);
                    }
                    else
                    {
                        _state = ParseState.InLiteral;
                    }
                    break;

                case ParseState.ExpectKeyOrEnd:
                    if (c == '}')
                    {
                        PopFrame();
                    }
                    else if (c == '"')
                    {
                        StartString(isKey: true);
                    }
                    break;

                case ParseState.ExpectColon:
                    if (c == ':') _state = ParseState.ExpectValue;
                    break;

                case ParseState.ExpectCommaOrEnd:
                    if (c == ',')
                    {
                        if (_frames.Count > 0 && _frames.Peek().IsObject)
                        {
                            _state = ParseState.ExpectKeyOrEnd;
                        }
                        else if (_frames.Count > 0)
                        {
                            _frames.Peek().Index++;
                            _state = ParseState.ExpectValue;
                        }
                    }
                    else if (c == '}' || c == ']')
                    {
                        PopFrame();
                    }
                    break;
            }
        }

        FlushDelta();
    }

    /// <summary>Chiude lo streaming e invia gli ultimi frammenti in sospeso.</summary>
    public void Complete()
    {
        FlushDelta();
    }

    private void PushFrame(bool isObject)
    {
        _frames.Push(new Frame { IsObject = isObject });
    }

    private void PopFrame()
    {
        if (_frames.Count == 0)
        {
            _state = ParseState.Done;
            return;
        }

        var frame = _frames.Peek();
        var containerPath = GetPath(includeTopFrameKey: false);
        _frames.Pop();

        if (frame.IsObject && IsBlockPath(containerPath, out var opIndex, out var blockIndex))
        {
            Emit(new BlockStreamEvent
            {
                Kind = BlockStreamKinds.BlockEnd,
                OpIndex = opIndex,
                BlockIndex = blockIndex,
            });
        }

        if (_frames.Count == 0)
        {
            _state = ParseState.Done;
            return;
        }

        CompleteValue();
    }

    private void CompleteValue()
    {
        if (_frames.Count == 0)
        {
            _state = ParseState.Done;
            return;
        }

        var frame = _frames.Peek();
        if (frame.IsObject)
        {
            frame.Key = null;
        }
        // L'indice degli array avanza sul separatore ',' successivo, non alla fine del valore.
        _state = ParseState.ExpectCommaOrEnd;
    }

    private List<object> GetPath(bool includeTopFrameKey = true)
    {
        var frames = _frames.ToArray();
        var path = new List<object>();
        for (var i = frames.Length - 1; i >= 0; i--)
        {
            if (i == 0 && !includeTopFrameKey) continue;
            var frame = frames[i];
            if (frame.IsObject)
            {
                if (frame.Key is not null) path.Add(frame.Key);
            }
            else
            {
                path.Add(frame.Index);
            }
        }
        return path;
    }

    private static bool IsBlockPath(List<object> path, out int opIndex, out int blockIndex)
    {
        opIndex = -1;
        blockIndex = -1;
        if (path.Count == 4 &&
            path[0] is string s0 && s0 == "blockOps" &&
            path[1] is int op &&
            path[2] is string s2 && s2 == "blocks" &&
            path[3] is int block)
        {
            opIndex = op;
            blockIndex = block;
            return true;
        }
        return false;
    }

    private void StartString(bool isKey)
    {
        _state = ParseState.InString;
        _stringIsKey = isKey;
        _escape = false;
        _unicodeRemaining = 0;
        _unicodeBuffer.Clear();
        _target = StringTarget.None;
        _activeOpIndex = -1;
        _activeBlockIndex = -1;
        _activeRow = -1;
        _activeCol = -1;

        if (isKey)
        {
            _keyBuffer.Clear();
            return;
        }

        _target = ResolveTarget(GetPath());
        if (_target is StringTarget.OpType or StringTarget.AfterId or StringTarget.BlockId or StringTarget.BlockType or StringTarget.PageTitle)
        {
            _valueBuffer.Clear();
        }
    }

    private StringTarget ResolveTarget(List<object> path)
    {
        if (path.Count == 1 && path[0] is string rootKey)
        {
            return rootKey switch
            {
                "reply" => StringTarget.Reply,
                "pageTitle" => StringTarget.PageTitle,
                "inlineResult" => StringTarget.Inline,
                _ => StringTarget.None,
            };
        }

        if (path.Count >= 3 &&
            path[0] is string s0 && s0 == "blockOps" &&
            path[1] is int opIndex)
        {
            if (path.Count == 3 && path[2] is string opKey)
            {
                switch (opKey)
                {
                    case "type":
                        _activeOpIndex = opIndex;
                        return StringTarget.OpType;
                    case "afterId":
                        _activeOpIndex = opIndex;
                        return StringTarget.AfterId;
                    case "blockId":
                        _activeOpIndex = opIndex;
                        return StringTarget.BlockId;
                }
            }

            if (path.Count >= 5 &&
                path[2] is string s2 && s2 == "blocks" &&
                path[3] is int blockIndex)
            {
                if (path.Count == 5 && path[4] is string blockKey && blockKey == "type")
                {
                    _activeOpIndex = opIndex;
                    _activeBlockIndex = blockIndex;
                    return StringTarget.BlockType;
                }

                if (path.Count == 8 &&
                    path[4] is string s4 && s4 == "content" &&
                    path[5] is string s5 && s5 == "rich_text" &&
                    path[6] is int &&
                    path[7] is string textKey && textKey == "text")
                {
                    _activeOpIndex = opIndex;
                    _activeBlockIndex = blockIndex;
                    return StringTarget.BlockText;
                }

                if (path.Count == 8 &&
                    path[4] is string s4b && s4b == "content" &&
                    path[5] is string s5b && s5b == "table" &&
                    path[6] is int row &&
                    path[7] is int col)
                {
                    _activeOpIndex = opIndex;
                    _activeBlockIndex = blockIndex;
                    _activeRow = row;
                    _activeCol = col;
                    return StringTarget.TableCell;
                }
            }
        }

        return StringTarget.None;
    }

    private void ProcessStringChar(char c)
    {
        if (_unicodeRemaining > 0)
        {
            _unicodeBuffer.Append(c);
            _unicodeRemaining--;
            if (_unicodeRemaining == 0)
            {
                if (int.TryParse(_unicodeBuffer.ToString(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
                {
                    AppendDecoded((char)code);
                }
                _unicodeBuffer.Clear();
            }
            return;
        }

        if (_escape)
        {
            _escape = false;
            switch (c)
            {
                case '"': AppendDecoded('"'); break;
                case '\\': AppendDecoded('\\'); break;
                case '/': AppendDecoded('/'); break;
                case 'b': AppendDecoded('\b'); break;
                case 'f': AppendDecoded('\f'); break;
                case 'n': AppendDecoded('\n'); break;
                case 'r': AppendDecoded('\r'); break;
                case 't': AppendDecoded('\t'); break;
                case 'u':
                    _unicodeRemaining = 4;
                    _unicodeBuffer.Clear();
                    break;
                default: AppendDecoded(c); break;
            }
            return;
        }

        if (c == '\\')
        {
            _escape = true;
            return;
        }

        if (c == '"')
        {
            EndString();
            return;
        }

        AppendDecoded(c);
    }

    private void AppendDecoded(char c)
    {
        if (_stringIsKey)
        {
            _keyBuffer.Append(c);
            return;
        }

        switch (_target)
        {
            case StringTarget.Reply:
            case StringTarget.Inline:
            case StringTarget.BlockText:
            case StringTarget.TableCell:
                _deltaBuffer.Append(c);
                break;
            case StringTarget.PageTitle:
                _deltaBuffer.Append(c);
                _valueBuffer.Append(c);
                break;
            case StringTarget.OpType:
            case StringTarget.AfterId:
            case StringTarget.BlockId:
            case StringTarget.BlockType:
                _valueBuffer.Append(c);
                break;
        }
    }

    private void EndString()
    {
        FlushDelta();

        if (_stringIsKey)
        {
            if (_frames.Count > 0)
            {
                _frames.Peek().Key = _keyBuffer.ToString();
            }
            _stringIsKey = false;
            _target = StringTarget.None;
            _state = ParseState.ExpectColon;
            return;
        }

        switch (_target)
        {
            case StringTarget.OpType:
            case StringTarget.AfterId:
            case StringTarget.BlockId:
                UpdateOpInfo(_activeOpIndex, _target, _valueBuffer.ToString());
                break;
            case StringTarget.BlockType:
                EmitBlockStart(_activeOpIndex, _activeBlockIndex, _valueBuffer.ToString());
                break;
            case StringTarget.PageTitle:
                Emit(new BlockStreamEvent
                {
                    Kind = BlockStreamKinds.PageTitleEnd,
                    Delta = _valueBuffer.ToString(),
                });
                break;
        }

        _target = StringTarget.None;
        CompleteValue();
    }

    private void UpdateOpInfo(int opIndex, StringTarget target, string value)
    {
        if (opIndex < 0) return;
        if (!_ops.TryGetValue(opIndex, out var info))
        {
            info = new OpInfo();
            _ops[opIndex] = info;
        }
        switch (target)
        {
            case StringTarget.OpType: info.Type = value; break;
            case StringTarget.AfterId: info.AfterId = value; break;
            case StringTarget.BlockId: info.BlockId = value; break;
        }
        Emit(new BlockStreamEvent
        {
            Kind = BlockStreamKinds.OpInfo,
            OpIndex = opIndex,
            OpType = info.Type,
            AfterId = info.AfterId,
            BlockId = info.BlockId,
        });
    }

    private void EmitBlockStart(int opIndex, int blockIndex, string blockType)
    {
        if (opIndex < 0 || blockIndex < 0) return;
        _ops.TryGetValue(opIndex, out var info);
        Emit(new BlockStreamEvent
        {
            Kind = BlockStreamKinds.BlockStart,
            OpIndex = opIndex,
            BlockIndex = blockIndex,
            BlockType = blockType,
            OpType = info?.Type ?? AiBlockOpTypes.Append,
            AfterId = info?.AfterId,
            BlockId = info?.BlockId,
        });
    }

    private void FlushDelta()
    {
        if (_deltaBuffer.Length == 0) return;
        var delta = _deltaBuffer.ToString();
        _deltaBuffer.Clear();

        switch (_target)
        {
            case StringTarget.Reply:
                Emit(new BlockStreamEvent { Kind = BlockStreamKinds.Reply, Delta = delta });
                break;
            case StringTarget.PageTitle:
                Emit(new BlockStreamEvent { Kind = BlockStreamKinds.PageTitle, Delta = delta });
                break;
            case StringTarget.Inline:
                Emit(new BlockStreamEvent { Kind = BlockStreamKinds.Inline, Delta = delta });
                break;
            case StringTarget.BlockText:
                Emit(new BlockStreamEvent
                {
                    Kind = BlockStreamKinds.BlockDelta,
                    Delta = delta,
                    OpIndex = _activeOpIndex,
                    BlockIndex = _activeBlockIndex,
                });
                break;
            case StringTarget.TableCell:
                Emit(new BlockStreamEvent
                {
                    Kind = BlockStreamKinds.TableDelta,
                    Delta = delta,
                    OpIndex = _activeOpIndex,
                    BlockIndex = _activeBlockIndex,
                    Row = _activeRow,
                    Col = _activeCol,
                });
                break;
        }
    }

    private void Emit(BlockStreamEvent evt) => _onEvent(evt);
}
