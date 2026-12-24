namespace FastFileLib;

// A null argument count denotes a function handle, including callbacks assigned with ::name.
internal readonly record struct WaWScriptCall(string? Path, string Function, int Position, int? Arguments, bool Method);

/// <summary>Checks WaW source syntax without running scripts or emitting VM bytecode.</summary>
internal sealed class WaWScriptReader(string name, string source, int offset, string file)
{
    private enum Kind { End, Identifier, Number, String, Symbol }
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
    private int _loops;
    private int _switches;
    private readonly List<int> _lineStarts = [0];
    private int _scanned;
    private Token _token;

    public string Name => name;
    public string Source => source;
    public Dictionary<string, int> Functions { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, int> Includes { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<WaWScriptCall> Calls { get; } = [];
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
        int column = position - _lineStarts[line - 1] + 1;
        return new(code, incomplete ? WaWValidationSeverity.Incomplete : WaWValidationSeverity.Error,
            $"{Path.GetFileName(file)} / {name}({line},{column}) {message}", offset + position)
            { ScriptName = name, Line = line, Column = column, SourceFile = file };
    }

    private void Parse()
    {
        Next();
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
                }
                else
                    throw new ScriptError(directive.Start, $"Unsupported directive #{directive.Text}.", true);
                Expect(";");
                continue;
            }

            var function = Identifier();
            if (Functions.ContainsKey(function.Text))
                throw new ScriptError(function.Start, $"Duplicate function '{function.Text}'.");
            _function = function.Text;
            _locals.Clear();
            _reportedLocals.Clear();
            Expect("(");
            if (!Take(")"))
            {
                do
                {
                    var parameter = Identifier();
                    if (!_locals.Add(parameter.Text))
                        throw new ScriptError(parameter.Start, $"Duplicate parameter '{parameter.Text}'.");
                } while (Take(","));
                Expect(")");
            }
            Functions.Add(function.Text, _locals.Count);
            Block();
        }
    }

    private void Block()
    {
        Expect("{");
        while (!Take("}"))
        {
            if (_token.Kind == Kind.End)
                throw Expected("'}'");
            Statement();
        }
    }

    private void Statement()
    {
        Enter();
        switch (_token.Text)
        {
            case "{":
                Block();
                break;
            case "if":
            case "while":
            case "switch":
                string control = _token.Text;
                Next();
                Expect("(");
                Expression();
                Expect(")");
                if (control == "switch")
                {
                    _switches++;
                    Block();
                    _switches--;
                }
                else if (control == "while")
                    LoopBody();
                else
                {
                    // An assignment in the true branch cannot initialize the false branch.
                    // After the conditional, avoid speculating about which path was taken.
                    var before = new HashSet<string>(_locals, _locals.Comparer);
                    Statement();
                    if (Take("else"))
                    {
                        var whenTrue = _locals;
                        _locals = before;
                        Statement();
                        _locals.UnionWith(whenTrue);
                    }
                }
                break;
            case "for":
                Next();
                Expect("(");
                if (_token.Text != ";") Operation();
                Expect(";");
                if (_token.Text != ";") Expression();
                Expect(";");
                if (_token.Text != ")") Operation();
                Expect(")");
                LoopBody();
                break;
            case "case" or "default" when _switches == 0:
                throw new ScriptError(_token.Start, $"'{_token.Text}' outside a switch.");
            case "case":
                Next();
                Expression();
                Expect(":");
                break;
            case "default":
                Next();
                Expect(":");
                break;
            case "return":
                Next();
                if (_token.Text != ";") Expression();
                Expect(";");
                break;
            case "wait":
                Next();
                Expression();
                Expect(";");
                break;
            case "break" when _loops == 0 && _switches == 0:
                throw new ScriptError(_token.Start, "'break' outside a loop or switch.");
            case "continue" when _loops == 0:
                throw new ScriptError(_token.Start, "'continue' outside a loop.");
            case "break":
            case "continue":
            case "waittillframeend":
                Next();
                Expect(";");
                break;
            case ";":
                Next();
                break;
            default:
                Operation();
                Expect(";");
                break;
        }
        _depth--;
    }

    private void LoopBody()
    {
        _loops++;
        Statement();
        _loops--;
    }

    private void Operation()
    {
        bool called = Operand(out var local);
        if (_token.Text != "=") ReadLocal(local);
        if (_token.Text is "=" or "+=" or "-=" or "*=" or "/=" or "%=" or "|=" or "&=" or "^=")
        {
            Next();
            Expression();
            // The right side must see the old value, even for an implicit array creation.
            if (local is Token variable) _locals.Add(variable.Text);
        }
        else if (!Take("++") && !Take("--") && !called)
            throw Expected("an assignment or function call");
    }

    private void ReadLocal(Token? local)
    {
        if (local is not Token variable || _locals.Contains(variable.Text) ||
            variable.Text.ToLowerInvariant() is "self" or "level" or "game" or "anim" or "undefined" or "true" or "false" ||
            !_reportedLocals.Add(variable.Text))
            return;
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

    private bool Operand(out Token? local)
    {
        local = null;
        while (_token.Text is "-" or "!" or "~" or "+")
            Next();
        bool called = false;
        if (Take("("))
        {
            Expression();
            if (Take(","))
            {
                Expression();
                Expect(",");
                Expression();
            }
            Expect(")");
        }
        else if (Take("["))
        {
            if (!Take("]"))
            {
                IndirectCall();
                called = true;
            }
        }
        else if (Take("&"))
        {
            if (_token.Kind != Kind.String) throw Expected("a localized string");
            Next();
        }
        else if (_token.Kind is Kind.Number or Kind.String)
            Next();
        else if (Take("%") || Take("#"))
            Identifier();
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
                called = true;
            }
            else
            {
                var (path, function) = FunctionName();
                if (thread || _token.Text == "(")
                {
                    Call(path, function, method: false);
                    called = true;
                }
                else if (path != null)
                    Calls.Add(new(path, function.Text, function.Start, null, false));
                else
                    local = function;
            }
        }

        while (true)
        {
            if (Take("."))
            {
                ReadLocal(local);
                local = null;
                Identifier();
            }
            else if (Take("["))
            {
                if (_token.Text == "[")
                {
                    ReadLocal(local);
                    local = null;
                    IndirectCall();
                    called = true;
                }
                else
                {
                    Expression();
                    Expect("]");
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
                called = true;
            }
            else
                return called;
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
        int count = Arguments(capture);
        Calls.Add(new(path, function.Text, function.Start, count, method));
    }

    private int Arguments(bool capture = false)
    {
        Expect("(");
        if (Take(")")) return 0;
        int count = 0;
        do
        {
            if (capture && count > 0)
                _locals.Add(Identifier().Text);
            else
                Expression();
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
        while (_cursor < source.Length)
        {
            int start = _cursor;
            char ch = source[_cursor++];
            if (char.IsWhiteSpace(ch)) continue;
            if (ch == '/' && Peek == '/')
            {
                while (_cursor < source.Length && Peek is not ('\r' or '\n')) _cursor++;
                continue;
            }
            if (ch == '/' && Peek is '*' or '#')
            {
                string close = Peek == '*' ? "*/" : "#/";
                int end = source.IndexOf(close, _cursor + 1, StringComparison.Ordinal);
                if (end < 0) throw new ScriptError(start, $"Missing '{close}'.");
                _cursor = end + 2;
                continue;
            }
            Kind kind;
            if (ch == '"')
            {
                kind = Kind.String;
                while (Peek != '"')
                {
                    if (Peek is '\r' or '\n' or '\0')
                        throw new ScriptError(start, "Unterminated string.");
                    if (Peek == '\\' && _cursor + 1 < source.Length) _cursor++;
                    _cursor++;
                }
                _cursor++;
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
                if (_cursor < source.Length && source.AsSpan(start, 2) is "::" or "++" or "--" or "==" or "!="
                    or "<=" or ">=" or "&&" or "||" or "<<" or ">>" or "+=" or "-=" or "*=" or "/=" or "%=" or "|=" or "&=" or "^=")
                    _cursor++;
            }
            _token = new(kind, source[start.._cursor], start);
            return;
        }
        _token = new(Kind.End, "", source.Length);
    }
}
