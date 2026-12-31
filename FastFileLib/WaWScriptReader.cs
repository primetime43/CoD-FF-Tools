namespace FastFileLib;

// A null argument count denotes a function handle, including callbacks assigned with ::name.
internal readonly record struct WaWScriptCall(string? Path, string Function, int Position, int? Arguments, bool Method);

/// <summary>Checks WaW source syntax without running scripts or emitting VM bytecode.</summary>
internal sealed class WaWScriptReader(string name, string source, int offset, string file, WaWScriptDocument? editor = null)
{
    private enum Kind { End, Identifier, Number, String, Symbol }
    private enum OperandKind { Value, Writable, Call }
    private readonly record struct Token(Kind Kind, string Text, int Start);
    private sealed class ScriptError(int position, string message, bool unsupported = false) : Exception(message)
    {
        public int Position => position;
        public bool Unsupported => unsupported;
    }

    private HashSet<string> _locals = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _reportedLocals = new(StringComparer.OrdinalIgnoreCase);
    private string _function = "";
    private int _cursor;
    private int _depth;
    private int _braces;
    private bool _hasAnimTree;
    private ExitPaths? _breaks;
    private ExitPaths? _continues;
    private List<Token>? _updateReads;
    private Token _previous;
    private readonly List<int> _lineStarts = [0];
    private int _scanned;
    private Token _token;

    // Only locals assigned on every path reaching a join can be read after it.
    private sealed class ExitPaths
    {
        public HashSet<string>? Assigned { get; private set; }

        public void Add(HashSet<string> locals)
        {
            if (Assigned == null) Assigned = new(locals, locals.Comparer);
            else Assigned.IntersectWith(locals);
        }
    }

    public string Name => name;
    public string Source => source;
    public Dictionary<string, int> Functions { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, int> Includes { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<WaWScriptCall> Calls { get; } = [];
    internal List<(int Start, int End)> DeveloperBlocks { get; } = [];
    internal bool CollectDvars { get; init; }
    internal bool CollectZombies { get; init; }
    internal Dictionary<int, List<(int Start, int End)>>? ZombieArguments { get; private set; }
    internal Dictionary<int, (int Start, int End)>? Assignments { get; private set; }
    internal Dictionary<int, List<(int Start, int End)>> DvarArguments { get; } = [];
    internal Dictionary<int, string> EmptyDvarGuards { get; } = [];
    internal List<(string Label, int Offset, int Body, int End, int Switch)> StringCases { get; } = [];
    public List<WaWValidationIssue> Diagnostics { get; } = [];
    public int IndirectCalls { get; private set; }

    public WaWValidationIssue? Check()
    {
        try
        {
            int nul = source.IndexOf('\0');
            if (nul >= 0)
                throw new ScriptError(nul, "Early NUL would truncate the script buffer.");
            Parse();
            return null;
        }
        catch (ScriptError error)
        {
            return Issue(error.Position, error.Unsupported ? "script-unsupported" : "script-syntax",
                error.Message, error.Unsupported);
        }
    }

    public WaWValidationIssue Issue(int position, string code, string message, bool incomplete = false)
    {
        // Several different lookups can fail in one large script. Index each line once.
        while (_scanned < position)
        {
            int i = _scanned++;
            if (source[i] == '\n' || source[i] == '\r' && (i + 1 == source.Length || source[i + 1] != '\n'))
                _lineStarts.Add(i + 1);
        }
        int index = _lineStarts.BinarySearch(position);
        int line = index < 0 ? ~index : index + 1;
        int start = _lineStarts[line - 1];
        int column = position - start + 1;
        // Keep reports bounded even for minified scripts. Columns and zone offsets
        // refer to the original Latin-1 bytes. The caret uses the displayed snippet.
        int left = Math.Max(start, position - 80);
        int right = position;
        while (right < source.Length && right - position < 80 && source[right] is not ('\r' or '\n')) right++;
        var excerpt = new System.Text.StringBuilder();
        if (left > start) excerpt.Append("…");
        int caret = 0;
        for (int i = left; i <= right; i++)
        {
            if (i == position) caret = excerpt.Length + 1;
            if (i == right) break;
            char ch = source[i];
            if (ch == '\t') excerpt.Append(' ', 4 - excerpt.Length % 4);
            else if (ch == '\0') excerpt.Append("\\0");
            else excerpt.Append(char.IsControl(ch) ? ' ' : ch);
        }
        if (right < source.Length && source[right] is not ('\r' or '\n')) excerpt.Append("…");
        return new(code, incomplete ? WaWValidationSeverity.Incomplete : WaWValidationSeverity.Error,
            $"{Path.GetFileName(file)} / {name}({line},{column}) {message}", offset + position)
            { ScriptName = name, Line = line, Column = column, SourceFile = file,
                SourceLine = excerpt.ToString(), CaretColumn = caret, ScriptReason = message };
    }

    private void Parse()
    {
        Next();
        while (_token.Kind != Kind.End)
        {
            try { ParseDeclarations(); }
            catch (ScriptError error) when (editor != null && _braces > 0 && Diagnostics.Count < 100)
            {
                // In the editor a broken statement must not hide every later function.
                // The offline validator still stops at the first parse failure.
                Diagnostics.Add(Issue(error.Position, error.Unsupported ? "script-unsupported" : "script-syntax",
                    error.Message, error.Unsupported));
                if (_token.Kind == Kind.End) return;
                while (_braces > 0 && _token.Kind != Kind.End) Next();
                _depth = 0;
                _breaks = _continues = null;
                _updateReads = null;
                editor.EndFunction(_previous.Start + 1);
            }
        }
    }

    private void ParseDeclarations()
    {
        while (_token.Kind != Kind.End)
        {
            if (Take("#") || _token.Text == "include")
            {
                var directive = Identifier();
                if (directive.Text == "include")
                {
                    int start = _token.Start;
                    string path = Identifier().Text;
                    while (_token.Text is "\\" or "/")
                    {
                        do Next(); while (_token.Text is "\\" or "/");
                        path += "/" + Identifier().Text;
                        if (path.Length >= 0x400) throw new ScriptError(start, "Script path too long.");
                    }
                    if (!Includes.TryAdd(path, start))
                        throw new ScriptError(start, $"Duplicate #include '{path}'.");
                }
                else if (directive.Text == "using_animtree")
                {
                    Expect("(");
                    if (_token.Kind != Kind.String)
                        throw Expected("an animation tree name");
                    Next();
                    Expect(")");
                    _hasAnimTree = true;
                }
                else
                    throw new ScriptError(directive.Start, $"Unsupported directive #{directive.Text}.", true);
                Expect(";");
                continue;
            }

            var function = Identifier();
            if (IsBuiltinValue(function.Text) || IsStatementKeyword(function.Text))
                throw new ScriptError(function.Start, $"Illegal function name '{function.Text}'.");
            if (Functions.ContainsKey(function.Text))
                throw new ScriptError(function.Start, $"Duplicate function '{function.Text}'.");
            _function = function.Text;
            _locals.Clear();
            _reportedLocals.Clear();
            List<string>? parameters = editor != null ? [] : null;
            Expect("(");
            if (!Take(")"))
            {
                do
                {
                    var parameter = Identifier();
                    if (_locals.Contains(parameter.Text))
                        throw new ScriptError(parameter.Start, $"Duplicate parameter '{parameter.Text}'.");
                    Declare(parameter);
                    parameters?.Add(parameter.Text);
                } while (Take(","));
                Expect(")");
            }
            Functions.Add(function.Text, _locals.Count);
            editor?.BeginFunction(function.Text, function.Start, parameters!);
            Block();
            editor?.EndFunction(_previous.Start + 1);
        }
    }

    private bool Block()
    {
        Expect("{");
        bool fallsThrough = true;
        while (!Take("}"))
        {
            if (_token.Kind == Kind.End)
                throw Expected("'}'");
            fallsThrough &= Statement();
        }
        return fallsThrough;
    }

    private bool Statement()
    {
        Enter();
        bool fallsThrough = true;
        switch (_token.Text)
        {
            case "{":
                fallsThrough = Block();
                break;
            case "if":
            case "while":
            case "switch":
                string control = _token.Text;
                int controlOffset = _token.Start;
                Next();
                Expect("(");
                int conditionStart = _token.Start;
                bool dvarGuard = CollectDvars && control == "if" && _token.Text.Equals("getdvar", StringComparison.OrdinalIgnoreCase);
                bool always = Condition(control == "while");
                int conditionEnd = _token.Start;
                Expect(")");
                if (dvarGuard && DvarArguments.TryGetValue(conditionStart, out var args) && args.Count == 1)
                {
                    string key = source[args[0].Start..args[0].End];
                    if (key.StartsWith('"') && Tokens(conditionStart, conditionEnd).Equals($"getdvar({key})==\"\"", StringComparison.OrdinalIgnoreCase))
                    {
                        int first = _token.Start;
                        if (_token.Text == "{")
                        {
                            var reader = new WaWScriptReader(name, source, offset, file) { _cursor = this._cursor };
                            reader.ReadToken();
                            first = reader._token.Start;
                        }
                        EmptyDvarGuards[first] = key;
                    }
                }
                if (control == "switch")
                    fallsThrough = SwitchBody(controlOffset);
                else if (control == "while")
                    fallsThrough = LoopBody(always, []);
                else
                {
                    var before = new HashSet<string>(_locals, _locals.Comparer);
                    bool thenContinues = Statement();
                    var whenTrue = _locals;
                    _locals = before;
                    bool elseContinues = !Take("else") || Statement();
                    if (!elseContinues) _locals = whenTrue;
                    else if (thenContinues) _locals.IntersectWith(whenTrue);
                    fallsThrough = thenContinues || elseContinues;
                }
                break;
            case "for":
                Next();
                Expect("(");
                if (_token.Text != ";") Operation();
                Expect(";");
                bool unconditional = _token.Text == ";" || Condition(loop: true);
                Expect(";");
                // The update is written before the body but runs after a normal
                // iteration or a continue. Its writes cannot initialize the body.
                var reads = new List<Token>();
                if (_token.Text != ")")
                {
                    var beforeUpdate = new HashSet<string>(_locals, _locals.Comparer);
                    _updateReads = reads;
                    Operation();
                    _updateReads = null;
                    _locals = beforeUpdate;
                }
                Expect(")");
                fallsThrough = LoopBody(unconditional, reads);
                break;
            case "case" or "default":
                throw new ScriptError(_token.Start, $"'{_token.Text}' outside a switch or nested inside another statement.");
            case "return":
                Next();
                if (_token.Text != ";") Expression();
                Expect(";");
                fallsThrough = false;
                break;
            case "wait":
                Next();
                Expression();
                Expect(";");
                break;
            case "break" when _breaks == null:
                throw new ScriptError(_token.Start, "'break' outside a loop or switch.");
            case "continue" when _continues == null:
                throw new ScriptError(_token.Start, "'continue' outside a loop.");
            case "break":
            case "continue":
                (_token.Text == "break" ? _breaks : _continues)!.Add(_locals);
                fallsThrough = false;
                Next();
                Expect(";");
                break;
            case "waittillframeend":
                Next();
                Expect(";");
                break;
            case ";":
                Next();
                break;
            default:
                Operation(statement: true);
                Expect(";");
                break;
        }
        _depth--;
        return fallsThrough;
    }

    private bool Condition(bool loop)
    {
        int start = _token.Start;
        Expression();
        if (!loop || _previous.Start != start) return false;
        if (_previous.Text is "0" or "false")
            throw new ScriptError(start, "Loop condition cannot be always false.");
        return _previous.Text is "1" or "true";
    }

    private bool LoopBody(bool unconditional, List<Token> updateReads)
    {
        var outer = _breaks;
        var outerContinues = _continues;
        _breaks = new ExitPaths();
        _continues = new ExitPaths();
        if (!unconditional) _breaks.Add(_locals);
        if (Statement()) _continues.Add(_locals);
        if (_continues.Assigned != null)
        {
            _locals = _continues.Assigned;
            foreach (var read in updateReads) ReadLocal(read);
        }
        _continues = outerContinues;
        var exits = _breaks.Assigned;
        _breaks = outer;
        if (exits != null) _locals = exits;
        return exits != null;
    }

    private bool SwitchBody(int controlOffset)
    {
        Expect("{");
        var outer = _breaks;
        _breaks = new ExitPaths();
        var before = _locals;
        var labels = new HashSet<string>(StringComparer.Ordinal);
        List<Token>? pending = editor == null ? null : [];
        int body = -1;
        void FinishGroup(int end)
        {
            if (pending == null || body < 0) return;
            foreach (var label in pending) StringCases.Add((label.Text[1..^1], label.Start, body, end, controlOffset));
            pending.Clear();
            body = -1;
        }
        bool fallsThrough = false;
        while (!Take("}"))
        {
            if (_token.Kind == Kind.End) throw Expected("'}'");
            if (_token.Text is not ("case" or "default"))
            {
                if (labels.Count == 0) throw Expected("a case or default label");
                if (body < 0) body = _token.Start;
                fallsThrough &= Statement();
                continue;
            }

            int start = _token.Start;
            FinishGroup(start);
            if (labels.Count >= 512) throw new ScriptError(start, "Switch exceeds 512 labels.");
            string key = "default";
            if (Take("case"))
            {
                start = _token.Start;
                bool negative = Take("-");
                if (_token.Kind == Kind.String && !negative)
                {
                    key = _token.Text;
                    pending?.Add(_token);
                }
                else if (_token.Kind == Kind.Number && !_token.Text.Contains('.'))
                {
                    // BLUS30192 MP 0x4BD608 / SP 0x517B70 validate the biased array index.
                    if (!int.TryParse(_token.Text, out int magnitude) || magnitude > (negative ? 0x7EA002 : 0x7FFFFF))
                        throw new ScriptError(start, "Case index out of range. Use an integer from -8298498 to 8388607.");
                    key = (negative ? -magnitude : magnitude).ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
                else
                    throw new ScriptError(start, "Case expression must be an integer or string.");
                Next();
            }
            else Next();
            if (!labels.Add(key))
                throw new ScriptError(start, key == "default" ? "Duplicate default label." : $"Duplicate case {key}.");
            Expect(":");
            // Every label can be entered directly, even when the previous case falls through.
            _locals = new(before, before.Comparer);
            fallsThrough = true;
        }
        FinishGroup(_previous.Start);
        if (!labels.Contains("default")) _breaks.Add(before);
        if (fallsThrough) _breaks.Add(_locals);
        var exits = _breaks.Assigned;
        _breaks = outer;
        if (exits != null) _locals = exits;
        return exits != null;
    }

    private void Operation(bool statement = false)
    {
        int start = _token.Start;
        var kind = Operand(out var local);
        bool assign = _token.Text is "=" or "+=" or "-=" or "*=" or "/=" or "%=" or "|=" or "&=" or "^=";
        if ((assign || _token.Text is "++" or "--") && kind != OperandKind.Writable)
            throw new ScriptError(start, "Invalid assignment target. Expected a variable, field or array element.");
        if (_token.Text != "=") ReadLocal(local);
        if (assign)
        {
            bool capture = statement && CollectZombies && _token.Text == "=";
            Next();
            int value = _token.Start;
            Expression();
            if (capture) (Assignments ??= [])[start] = (value, _previous.Start + _previous.Text.Length);
            // The right side must see the old value, even for an implicit array creation.
            if (local is Token variable && !IsBuiltinValue(variable.Text)) Declare(variable);
        }
        else if (!Take("++") && !Take("--") && kind != OperandKind.Call)
            throw Expected("an assignment or function call");
    }

    private static bool IsBuiltinValue(string text) =>
        text.ToLowerInvariant() is "self" or "level" or "game" or "anim" or "undefined" or "true" or "false";

    private static bool IsStatementKeyword(string text) => text is
        "if" or "else" or "for" or "while" or "switch" or "case" or "default" or "break" or
        "continue" or "return" or "thread" or "wait" or "waittillframeend";

    private void Declare(Token variable)
    {
        if (IsBuiltinValue(variable.Text) || IsStatementKeyword(variable.Text))
            throw new ScriptError(variable.Start, $"'{variable.Text}' cannot be used as a local variable.");
        if (_locals.Add(variable.Text) && _locals.Count > 64)
            throw new ScriptError(variable.Start, $"Local variable limit of 64 exceeded in '{_function}'.");
        editor?.Declare(variable.Text, variable.Start);
    }

    private void ReadLocal(Token? local)
    {
        if (local is not Token variable || _locals.Contains(variable.Text) || IsBuiltinValue(variable.Text))
            return;
        if (_updateReads != null)
        {
            _updateReads.Add(variable);
            return;
        }
        if (!_reportedLocals.Add(variable.Text)) return;
        Diagnostics.Add(Issue(variable.Start, "script-variable",
            $"Uninitialized variable '{variable.Text}' in '{_function}'."));
    }

    // Precedence affects code generation, but all binary operators need a following operand.
    private void Expression()
    {
        Enter();
        Operand(out var local);
        ReadLocal(local);
        while (_token.Text is "+" or "-" or "*" or "/" or "%" or "==" or "!=" or "<" or ">" or "<=" or ">="
            or "&&" or "||" or "&" or "|" or "^" or "<<" or ">>")
        {
            Next();
            Operand(out local);
            ReadLocal(local);
        }
        _depth--;
    }

    private void ParenthesizedExpression()
    {
        if (_token.Text == ")") throw Expected("one expression or three vector components");
        int? invalid = null;
        bool constants = true;
        Component();
        if (Take(","))
        {
            Component();
            if (!Take(",")) throw Expected("a third vector component after ','");
            Component();
            if (_token.Text == ",") throw new ScriptError(_token.Start, "A vector requires exactly three components.");
            if (constants && invalid is int position)
                throw new ScriptError(position, "A constant vector requires numeric components.");
        }
        Expect(")");

        void Component()
        {
            var start = _token;
            Expression();
            if (_previous.Start != start.Start) constants = false;
            else if (start.Kind == Kind.String || start.Text == "undefined") invalid ??= start.Start;
            else if (start.Kind != Kind.Number) constants = false;
        }
    }

    private OperandKind Operand(out Token? local)
    {
        local = null;
        int start = _token.Start;
        while (_token.Text is "-" or "!" or "~" or "+")
            Next();
        bool unary = start != _token.Start;
        var kind = OperandKind.Value;
        if (Take("("))
            ParenthesizedExpression();
        else if (Take("["))
        {
            if (!Take("]"))
            {
                IndirectCall();
                kind = OperandKind.Call;
            }
        }
        else if (Take("&"))
        {
            if (_token.Kind != Kind.String) throw Expected("a localized string");
            Next();
        }
        else if (_token.Kind is Kind.Number or Kind.String)
            Next();
        else if (_token.Text is "%" or "#")
        {
            if (!_hasAnimTree)
                throw new ScriptError(_token.Start, "Animation reference requires a preceding #using_animtree directive.");
            Next();
            Identifier();
        }
        else if (_token.Text == "$")
            throw new ScriptError(_token.Start, "'$' can only be used in the script debugger.");
        else if (Take("::"))
        {
            var handle = Identifier();
            Calls.Add(new(null, handle.Text, handle.Start, null, false));
        }
        else
        {
            bool thread = Take("thread");
            if (thread && Take("["))
            {
                IndirectCall();
                kind = OperandKind.Call;
            }
            else
            {
                var (path, function) = FunctionName();
                if (thread || _token.Text == "(")
                {
                    Call(path, function, method: false);
                    kind = OperandKind.Call;
                }
                else if (path != null)
                    Calls.Add(new(path, function.Text, function.Start, null, false));
                else
                {
                    local = function;
                    if (!IsBuiltinValue(function.Text)) kind = OperandKind.Writable;
                }
            }
        }

        while (true)
        {
            if (Take("."))
            {
                ReadLocal(local);
                local = null;
                Identifier();
                kind = OperandKind.Writable;
            }
            else if (Take("["))
            {
                if (_token.Text == "[")
                {
                    ReadLocal(local);
                    local = null;
                    IndirectCall();
                    kind = OperandKind.Call;
                }
                else
                {
                    Expression();
                    Expect("]");
                    kind = OperandKind.Writable;
                }
            }
            else if (_token.Kind == Kind.Identifier && _token.Text is not ("else" or "case" or "default"))
            {
                ReadLocal(local);
                local = null;
                if (Take("thread") && Take("["))
                    IndirectCall();
                else
                {
                    var (path, function) = FunctionName();
                    Call(path, function, method: true);
                }
                kind = OperandKind.Call;
            }
            else
                return unary ? OperandKind.Value : kind;
        }
    }

    private (string? Path, Token Function) FunctionName()
    {
        var first = Identifier();
        string path = first.Text;
        while (_token.Text == "\\" || IsQualifiedPath())
        {
            Next();
            path += "/" + Identifier().Text;
            if (path.Length >= 0x400) throw new ScriptError(first.Start, "Script path too long.");
        }
        if (Take("::")) return (path, Identifier());
        if (path != first.Text) throw Expected("'::'");
        return (null, first);

        // A plain slash is division unless the adjoining name ends in a namespace qualifier.
        bool IsQualifiedPath()
        {
            if (_token.Text != "/") return false;
            int i = _cursor;
            while (i < source.Length && i - first.Start < 0x400 &&
                (char.IsAsciiLetterOrDigit(source[i]) || source[i] is '_' or '/' or '\\')) i++;
            return source.AsSpan(i).StartsWith("::");
        }
    }

    private void IndirectCall()
    {
        Expect("[");
        Expression();
        Expect("]");
        Expect("]");
        IndirectCalls++;
        Arguments();
    }

    private void Call(string? path, Token function, bool method)
    {
        // Only waittill binds output locals. waittillmatch consumes comparison expressions.
        bool capture = method && path == null && function.Text.Equals("waittill", StringComparison.OrdinalIgnoreCase);
        bool zombie = CollectZombies && !method && WaWZombieGameplay.TracksCall(function.Text);
        var spans = zombie || CollectDvars && path == null && WaWDvars.IsOperation(function.Text) ? new List<(int, int)>() : null;
        int count = Arguments(capture, spans);
        if (zombie) (ZombieArguments ??= [])[function.Start] = spans!;
        else if (spans != null) DvarArguments[function.Start] = spans;
        Calls.Add(new(path, function.Text, function.Start, count, method));
    }

    private int Arguments(bool capture = false, List<(int Start, int End)>? spans = null)
    {
        Expect("(");
        if (Take(")")) return 0;
        int count = 0;
        do
        {
            int start = _token.Start;
            if (capture && count > 0)
                Declare(Identifier());
            else
                Expression();
            spans?.Add((start, _previous.Start + _previous.Text.Length));
            if (++count > 256)
                throw new ScriptError(_token.Start, "Argument count exceeds 256.");
        } while (Take(","));
        Expect(")");
        return count;
    }

    private void Enter()
    {
        if (++_depth > 128)
            throw new ScriptError(_token.Start, "Source exceeds the supported nesting depth.", true);
    }

    private Token Identifier()
    {
        var token = _token;
        if (token.Kind != Kind.Identifier) throw Expected("an identifier");
        Next();
        return token;
    }

    private ScriptError Expected(string value) => new(_token.Start,
        $"Expected {value}, found " + (_token.Kind == Kind.End ? "end of script." :
            _token.Kind == Kind.String ? "a string." : $"'{_token.Text}'."));

    private void Expect(string text)
    {
        if (!Take(text)) throw Expected($"'{text}'");
    }

    private bool Take(string text)
    {
        if (_token.Text != text) return false;
        Next();
        return true;
    }

    private char Peek => _cursor < source.Length ? source[_cursor] : '\0';

    private void Next()
    {
        _previous = _token;
        if (editor != null)
        {
            if (_previous.Text == "{") _braces++;
            if (_previous.Text == "}") _braces--;
        }
        ReadToken();
        while (_token.Text == "/#")
        {
            int start = _token.Start;
            ReadToken();
            while (_token.Text != "#/")
            {
                if (_token.Kind == Kind.End)
                {
                    editor?.Ignore(start, source.Length + 1);
                    throw new ScriptError(start, "Missing '#/'.");
                }
                if (_token.Text == "/#") throw new ScriptError(_token.Start, "Developer sections cannot be nested.");
                bool directive = _token.Text == "#";
                ReadToken();
                if (directive && _token.Text == "using_animtree")
                    throw new ScriptError(_token.Start, "#using_animtree cannot appear inside a developer section.");
            }
            if (editor != null) DeveloperBlocks.Add((start, _cursor));
            editor?.Ignore(start, _cursor);
            ReadToken();
        }
        if (_token.Text == "#/") throw new ScriptError(_token.Start, "'#/' has no matching '/#'.");
    }

    // Use the same lexer and developer-section rules as the parser for scoped source edits.
    internal (string Text, int Offset)[] FunctionTokens(WaWScriptFunction function)
    {
        var reader = new WaWScriptReader(name, source, offset, file) { _cursor = function.Offset };
        var tokens = new List<(string, int)>();
        for (reader.Next(); reader._token.Start < function.End && reader._token.Kind != Kind.End; reader.Next())
            tokens.Add((reader._token.Text, reader._token.Start));
        return tokens.ToArray();
    }

    private WaWScriptReader ArgumentsOf(WaWScriptCall call)
    {
        var reader = new WaWScriptReader(name, source, offset, file) { _cursor = call.Position };
        reader.Next();
        reader.Next();
        return reader;
    }

    // Recognize a direct Dvar switch or a local read immediately followed by its switch.
    internal (string Key, string? Variable)? DvarSwitch(int position)
    {
        if (editor?.FunctionAt(position) is not { } function) return null;
        var reader = new WaWScriptReader(name, source, offset, file) { _cursor = function.Offset };
        var previous = new Queue<Token>(7);
        reader.Next();
        while (reader._token.Start < position && reader._token.Kind != Kind.End)
        {
            if (previous.Count == 7) previous.Dequeue();
            previous.Enqueue(reader._token);
            reader.Next();
        }
        if (!reader.Take("switch") || !reader.Take("(")) return null;
        string selector = reader._token.Text;
        reader.Next();
        if (selector.Equals("getdvar", StringComparison.OrdinalIgnoreCase) && reader.Take("(") && reader._token.Kind == Kind.String)
        {
            string key = reader._token.Text[1..^1];
            reader.Next();
            if (reader.Take(")") && reader._token.Text == ")") return (key, null);
        }
        if (reader._token.Text == ")" && previous.ToArray() is
            [{ Kind: Kind.Identifier } variable, { Text: "=" }, var read, { Text: "(" }, { Kind: Kind.String } value, { Text: ")" }, { Text: ";" }] &&
            variable.Text == selector && read.Text.Equals("getdvar", StringComparison.OrdinalIgnoreCase))
            return (value.Text[1..^1], selector);
        return null;
    }

    // Compare the complete statement, including the terminator. Comments and whitespace are trivia.
    internal string Tokens(int start, int end)
    {
        var reader = new WaWScriptReader(name, source, offset, file) { _cursor = start };
        var result = new System.Text.StringBuilder();
        for (reader.ReadToken(); reader._token.Start < end && reader._token.Kind != Kind.End; reader.ReadToken())
            result.Append(reader._token.Text);
        return result.ToString();
    }

    // Resolve only getent(literal, "targetname"), getent(parameter, ...) and literal + parameter.
    internal (string Prefix, string? Parameter)? TargetName(WaWScriptCall call)
    {
        var reader = ArgumentsOf(call);
        if (!reader.Take("(")) return null;
        string prefix = "";
        string? parameter = null;
        bool literal = reader._token.Kind == Kind.String;
        if (literal)
        {
            prefix = reader._token.Text[1..^1];
            reader.Next();
        }
        if (!literal || reader.Take("+"))
        {
            if (reader._token.Kind != Kind.Identifier) return null;
            parameter = reader._token.Text;
            reader.Next();
        }
        if (!reader.Take(",") || !reader.Take("\"targetname\"") || reader._token.Text != ")") return null;
        return (prefix, parameter);
    }

    // Reuse the lexer for literal arguments. Stop at the first expression or indirect value.
    internal IEnumerable<string> LeadingStrings(WaWScriptCall call)
    {
        var reader = ArgumentsOf(call);
        if (!reader.Take("(")) yield break;
        while (reader._token.Kind == Kind.String)
        {
            string literal = reader._token.Text[1..^1];
            reader.Next();
            if (reader._token.Text is not ("," or ")")) yield break;
            yield return literal;
            if (!reader.Take(",")) yield break;
        }
    }

    // Formatting needs the original comment text, including punctuation inside it.
    internal static IEnumerable<(string Text, int Start)> SourceTokens(string source)
    {
        var reader = new WaWScriptReader("", source, 0, "");
        while (true)
        {
            try { reader.ReadToken(includeComments: true); }
            catch (ScriptError error)
            {
                throw new FormatException($"Line {source.AsSpan(0, error.Position).Count('\n') + 1}: {error.Message}", error);
            }
            if (reader._token.Kind == Kind.End) yield break;
            yield return (reader._token.Text, reader._token.Start);
        }
    }

    internal static bool IsSymbolPair(ReadOnlySpan<char> pair) =>
        pair is "/#" or "#/" or "::" or "++" or "--" or "==" or "!="
        or "<=" or ">=" or "&&" or "||" or "<<" or ">>" or "+=" or "-=" or "*=" or "/=" or "%=" or "|=" or "&=" or "^=";

    private void ReadToken(bool includeComments = false)
    {
        while (_cursor < source.Length)
        {
            int start = _cursor;
            char ch = source[_cursor++];
            if (char.IsWhiteSpace(ch)) continue;
            if (ch == '/' && Peek == '/')
            {
                while (_cursor < source.Length && Peek is not ('\r' or '\n')) _cursor++;
                editor?.Ignore(start, _cursor + 1);
                if (!includeComments) continue;
                _token = new(Kind.Symbol, source[start.._cursor], start);
                return;
            }
            if (ch == '/' && Peek == '*')
            {
                int end = source.IndexOf("*/", _cursor + 1, StringComparison.Ordinal);
                editor?.Ignore(start, end < 0 ? source.Length + 1 : end + 2);
                if (end < 0) throw new ScriptError(start, "Missing '*/'.");
                _cursor = end + 2;
                if (!includeComments) continue;
                _token = new(Kind.Symbol, source[start.._cursor], start);
                return;
            }
            Kind kind;
            if (ch == '"')
            {
                kind = Kind.String;
                while (Peek != '"')
                {
                    if (Peek is '\r' or '\n' or '\0')
                    {
                        editor?.Ignore(start, _cursor + 1);
                        throw new ScriptError(start, "Unterminated string.");
                    }
                    if (Peek == '\\' && _cursor + 1 < source.Length) _cursor++;
                    _cursor++;
                }
                _cursor++;
                editor?.Ignore(start, _cursor);
            }
            else if (char.IsAsciiLetter(ch) || ch == '_')
            {
                kind = Kind.Identifier;
                while (char.IsAsciiLetterOrDigit(Peek) || Peek == '_') _cursor++;
            }
            else if (char.IsAsciiDigit(ch) || ch == '.' && char.IsAsciiDigit(Peek))
            {
                kind = Kind.Number;
                while (char.IsAsciiDigit(Peek)) _cursor++;
                if (ch != '.' && Peek == '.')
                {
                    _cursor++;
                    while (char.IsAsciiDigit(Peek)) _cursor++;
                }
            }
            else
            {
                kind = Kind.Symbol;
                if (_cursor < source.Length && IsSymbolPair(source.AsSpan(start, 2)))
                    _cursor++;
            }
            _token = new(kind, source[start.._cursor], start);
            return;
        }
        _token = new(Kind.End, "", source.Length);
    }
}
