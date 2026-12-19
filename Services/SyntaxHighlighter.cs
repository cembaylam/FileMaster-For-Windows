namespace FileMaster.Services;

public enum Tok : byte { Plain, Comment, String, Number, Keyword, Type, Tag, Attr, AttrValue, Preproc, Heading }

/// <summary>A run of text of one kind. The spans returned by <see cref="SyntaxHighlighter.Tokenize"/> cover the whole text, in order.</summary>
public readonly record struct CodeSpan(int Start, int Length, Tok Kind);

/// <summary>
/// Small, dependency-free syntax tokenizer for the code/text preview: C-like languages, scripting languages, JSON, XML/HTML/XAML
/// (with embedded script and style), CSS, key/value formats (yaml, ini, toml) and Markdown. It is a single linear pass over the
/// text, so it stays fast enough to run on every selection change; callers run it off the UI thread.
/// </summary>
public static class SyntaxHighlighter
{
    // ---------------------------------------------------------------- language table

    private sealed class Lang
    {
        public string[] LineComments = Array.Empty<string>();
        public (string Start, string End)[] BlockComments = Array.Empty<(string, string)>();
        public char[] Quotes = { '"', '\'' };
        public bool BacktickStrings;     // js template literals, go raw strings (may span lines)
        public bool TripleQuotes;        // python """ and '''
        public bool VerbatimAt;          // C# @"..." and $"..."
        public bool Preproc;             // '#' directives at the start of a line (C family)
        public bool DollarVars;          // $name variables (PowerShell, shell)
        public bool PascalTypes;         // PascalCase identifiers are types
        public bool IgnoreCase;
        public bool JsonKeys;            // "key": -> attribute colour
        public HashSet<string> Keywords = new();
    }

    private static HashSet<string> Words(string s, bool ignoreCase = false) =>
        new(s.Split(' ', StringSplitOptions.RemoveEmptyEntries), ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private static readonly (string Start, string End)[] CBlock = { ("/*", "*/") };

    private static readonly Dictionary<string, Lang> Langs = new()
    {
        ["csharp"] = new Lang
        {
            LineComments = new[] { "//" }, BlockComments = CBlock, VerbatimAt = true, Preproc = true, PascalTypes = true,
            Keywords = Words("abstract as base bool break byte case catch char checked class const continue decimal default delegate do double else enum event explicit extern false finally fixed float for foreach goto if implicit in int interface internal is lock long namespace new null object operator out override params private protected public readonly ref return sbyte sealed short sizeof stackalloc static string struct switch this throw true try typeof uint ulong unchecked unsafe ushort using virtual void volatile while var async await record init required partial get set value when yield nameof dynamic global with and or not"),
        },
        ["js"] = new Lang
        {
            LineComments = new[] { "//" }, BlockComments = CBlock, BacktickStrings = true, PascalTypes = true,
            Keywords = Words("break case catch class const continue debugger default delete do else export extends finally for function if import in instanceof let new return super switch this throw try typeof var void while with yield async await of static get set true false null undefined interface type enum implements private public protected readonly abstract as from namespace declare number string boolean any"),
        },
        ["java"] = new Lang
        {
            LineComments = new[] { "//" }, BlockComments = CBlock, PascalTypes = true,
            Keywords = Words("abstract assert boolean break byte case catch char class const continue default do double else enum extends final finally float for goto if implements import instanceof int interface long native new null package private protected public return short static strictfp super switch synchronized this throw throws transient true false try void volatile while var val fun when object companion data sealed override lateinit"),
        },
        ["cpp"] = new Lang
        {
            LineComments = new[] { "//" }, BlockComments = CBlock, Preproc = true,
            Keywords = Words("auto break case char const continue default do double else enum extern float for goto if inline int long register return short signed sizeof static struct switch typedef union unsigned void volatile while class namespace template typename public private protected virtual new delete this using nullptr true false bool try catch throw constexpr"),
        },
        ["go"] = new Lang
        {
            LineComments = new[] { "//" }, BlockComments = CBlock, BacktickStrings = true,
            Keywords = Words("break case chan const continue default defer else fallthrough for func go goto if import interface map package range return select struct switch type var true false nil"),
        },
        ["rust"] = new Lang
        {
            LineComments = new[] { "//" }, BlockComments = CBlock, Quotes = new[] { '"' }, PascalTypes = true, // ' is a lifetime marker, not a string
            Keywords = Words("as async await break const continue crate dyn else enum extern false fn for if impl in let loop match mod move mut pub ref return self Self static struct super trait true type unsafe use where while"),
        },
        ["python"] = new Lang
        {
            LineComments = new[] { "#" }, TripleQuotes = true,
            Keywords = Words("and as assert async await break class continue def del elif else except False finally for from global if import in is lambda None nonlocal not or pass raise return True try while with yield self"),
        },
        ["shell"] = new Lang
        {
            LineComments = new[] { "#" }, Quotes = new[] { '"', '\'', '`' }, DollarVars = true,
            Keywords = Words("if then else elif fi for while until do done case esac function in select time echo export local return exit set unset source alias cd test"),
        },
        ["powershell"] = new Lang
        {
            LineComments = new[] { "#" }, BlockComments = new[] { ("<#", "#>") }, DollarVars = true, IgnoreCase = true,
            Keywords = Words("function filter param begin process end if elseif else switch foreach for while do until break continue return throw try catch finally in class enum using", true),
        },
        ["sql"] = new Lang
        {
            LineComments = new[] { "--" }, BlockComments = CBlock, Quotes = new[] { '\'', '"' }, IgnoreCase = true,
            Keywords = Words("select from where group by order having insert into values update set delete create alter drop table index view join inner left right outer full on as and or not null is in like between exists union all distinct limit offset case when then else end primary key foreign references default constraint unique check begin commit rollback declare exec execute procedure function trigger top asc desc count sum avg min max cast convert int varchar nvarchar bit datetime decimal", true),
        },
        ["batch"] = new Lang
        {
            LineComments = new[] { "::", "REM ", "rem " }, Quotes = new[] { '"' }, IgnoreCase = true,
            Keywords = Words("if else goto echo set call for in do exit not exist errorlevel setlocal endlocal pause start cd copy del dir move md rd type", true),
        },
        ["json"] = new Lang
        {
            LineComments = new[] { "//" }, BlockComments = CBlock, Quotes = new[] { '"' }, JsonKeys = true,
            Keywords = Words("true false null"),
        },
    };

    private static readonly Dictionary<string, string> ExtensionToLanguage = BuildExtensionMap();

    private static Dictionary<string, string> BuildExtensionMap()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Add(string lang, string exts) { foreach (var e in exts.Split(' ')) map["." + e] = lang; }
        Add("csharp", "cs csx");
        Add("js", "js mjs cjs jsx ts tsx");
        Add("java", "java kt kts");
        Add("cpp", "c h cpp hpp cc cxx hh");
        Add("go", "go");
        Add("rust", "rs");
        Add("python", "py pyw");
        Add("shell", "sh bash zsh");
        Add("powershell", "ps1 psm1 psd1");
        Add("sql", "sql");
        Add("batch", "bat cmd");
        Add("json", "json jsonc");
        Add("xml", "xml xaml csproj vbproj fsproj props targets config svg resx nuspec manifest wxs xsd xslt plist vsixmanifest slnx");
        Add("html", "html htm xhtml");
        Add("css", "css scss less");
        Add("kv", "yaml yml toml ini cfg conf properties editorconfig");
        Add("markdown", "md markdown");
        return map;
    }

    /// <summary>The language key for a file name, or null when the file should not be coloured.</summary>
    public static string? LanguageFor(string fileName) =>
        ExtensionToLanguage.TryGetValue(Path.GetExtension(fileName), out var lang) ? lang : null;

    // ---------------------------------------------------------------- entry point

    public static List<CodeSpan> Tokenize(string text, string language)
    {
        var spans = new List<CodeSpan>(Math.Max(16, text.Length / 6));
        switch (language)
        {
            case "xml": Xml(text, 0, text.Length, html: false, spans); break;
            case "html": Xml(text, 0, text.Length, html: true, spans); break;
            case "css": Css(text, 0, text.Length, spans); break;
            case "kv": KeyValue(text, spans); break;
            case "markdown": Markdown(text, spans); break;
            default:
                if (Langs.TryGetValue(language, out var lang)) Generic(text, 0, text.Length, lang, spans);
                else spans.Add(new CodeSpan(0, text.Length, Tok.Plain));
                break;
        }

        return spans;
    }

    private static void Emit(List<CodeSpan> o, int start, int end, Tok kind)
    {
        int len = end - start;
        if (len <= 0) return;
        if (o.Count > 0 && o[^1].Kind == kind && o[^1].Start + o[^1].Length == start)
            o[^1] = o[^1] with { Length = o[^1].Length + len };
        else
            o.Add(new CodeSpan(start, len, kind));
    }

    private static bool At(string t, int i, string s) => string.CompareOrdinal(t, i, s, 0, s.Length) == 0;

    private static int LineEnd(string t, int i, int end)
    {
        int j = t.IndexOf('\n', i, end - i);
        return j < 0 ? end : j;
    }

    // ---------------------------------------------------------------- generic (C-like, scripts, json)

    private static void Generic(string t, int start, int end, Lang L, List<CodeSpan> o)
    {
        int i = start;
        bool lineBlank = true; // only whitespace so far on this line
        var kwCmp = L.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        while (i < end)
        {
            char c = t[i];

            if (c == '\n') { Emit(o, i, i + 1, Tok.Plain); i++; lineBlank = true; continue; }
            if (char.IsWhiteSpace(c))
            {
                int j = i + 1;
                while (j < end && t[j] != '\n' && char.IsWhiteSpace(t[j])) j++;
                Emit(o, i, j, Tok.Plain);
                i = j;
                continue;
            }

            // line comments
            bool matched = false;
            foreach (var lc in L.LineComments)
            {
                if (i + lc.Length <= end && At(t, i, lc) && (!char.IsLetter(lc[0]) || lineBlank))
                {
                    int j = LineEnd(t, i, end);
                    Emit(o, i, j, Tok.Comment);
                    i = j;
                    matched = true;
                    break;
                }
            }

            if (matched) { lineBlank = false; continue; }

            // block comments
            foreach (var (bs, be) in L.BlockComments)
            {
                if (i + bs.Length <= end && At(t, i, bs))
                {
                    int k = t.IndexOf(be, i + bs.Length, end - i - bs.Length, StringComparison.Ordinal);
                    int e = k < 0 ? end : k + be.Length;
                    Emit(o, i, e, Tok.Comment);
                    i = e;
                    matched = true;
                    break;
                }
            }

            if (matched) { lineBlank = false; continue; }

            // preprocessor directive (#if, #include, #region ...): colour the directive word only
            if (L.Preproc && c == '#' && lineBlank)
            {
                int j = i + 1;
                while (j < end && (t[j] == ' ' || t[j] == '\t')) j++;
                while (j < end && char.IsLetter(t[j])) j++;
                Emit(o, i, j, Tok.Preproc);
                i = j;
                lineBlank = false;
                continue;
            }

            lineBlank = false;

            // python triple-quoted strings
            if (L.TripleQuotes && (c == '"' || c == '\'') && i + 2 < end && t[i + 1] == c && t[i + 2] == c)
            {
                int k = t.IndexOf(new string(c, 3), i + 3, end - i - 3, StringComparison.Ordinal);
                int e = k < 0 ? end : k + 3;
                Emit(o, i, e, Tok.String);
                i = e;
                continue;
            }

            // C# string prefixes: $"..." @"..." $@"..."
            int prefix = 0;
            bool verbatim = false;
            if (L.VerbatimAt && (c == '@' || c == '$'))
            {
                int p = i;
                while (p < end && (t[p] == '@' || t[p] == '$') && p - i < 2) { if (t[p] == '@') verbatim = true; p++; }
                if (p < end && t[p] == '"') prefix = p - i; else verbatim = false;
            }

            char q = prefix > 0 ? '"' : c;
            bool isQuote = prefix > 0 || Array.IndexOf(L.Quotes, c) >= 0 || (L.BacktickStrings && c == '`');
            if (isQuote)
            {
                bool multiline = verbatim || q == '`';
                int j = i + prefix + 1;
                while (j < end)
                {
                    char ch = t[j];
                    if (verbatim)
                    {
                        if (ch == '"') { if (j + 1 < end && t[j + 1] == '"') { j += 2; continue; } j++; break; }
                        j++;
                        continue;
                    }

                    if (ch == '\\' && q != '`' || ch == '\\') { j += 2; continue; }
                    if (ch == q) { j++; break; }
                    if (ch == '\n' && !multiline) break; // unterminated on this line: stop before the newline
                    j++;
                }

                j = Math.Min(j, end);
                var kind = Tok.String;
                if (L.JsonKeys)
                {
                    int n = j;
                    while (n < end && (t[n] == ' ' || t[n] == '\t')) n++;
                    if (n < end && t[n] == ':') kind = Tok.Attr; // "key":
                }

                Emit(o, i, j, kind);
                i = j;
                continue;
            }

            // numbers
            if (char.IsDigit(c) || (c == '.' && i + 1 < end && char.IsDigit(t[i + 1]) && (i == start || !char.IsLetterOrDigit(t[i - 1]))))
            {
                int j = i + 1;
                while (j < end && (char.IsLetterOrDigit(t[j]) || t[j] == '_' || (t[j] == '.' && j + 1 < end && char.IsDigit(t[j + 1])))) j++;
                Emit(o, i, j, Tok.Number);
                i = j;
                continue;
            }

            // identifiers, keywords, $variables
            if (char.IsLetter(c) || c == '_' || (L.DollarVars && c == '$'))
            {
                int j = i + 1;
                while (j < end && (char.IsLetterOrDigit(t[j]) || t[j] == '_')) j++;
                var word = t.AsSpan(i, j - i);

                Tok kind = Tok.Plain;
                if (c == '$') kind = Tok.Attr;
                else if (L.Keywords.GetAlternateLookup<ReadOnlySpan<char>>().Contains(word)) kind = Tok.Keyword;
                else if (L.PascalTypes && char.IsUpper(c) && word.Length > 1 && !IsAllUpper(word)) kind = Tok.Type;

                Emit(o, i, j, kind);
                i = j;
                continue;
            }

            Emit(o, i, i + 1, Tok.Plain); // punctuation, operators
            i++;
        }

        _ = kwCmp;
    }

    private static bool IsAllUpper(ReadOnlySpan<char> s)
    {
        foreach (var ch in s) if (char.IsLetter(ch) && !char.IsUpper(ch)) return false;
        return true;
    }

    // ---------------------------------------------------------------- XML / HTML / XAML

    private static readonly Lang JsInHtml = Langs["js"];

    private static void Xml(string t, int start, int end, bool html, List<CodeSpan> o)
    {
        int i = start;
        while (i < end)
        {
            int lt = t.IndexOf('<', i, end - i);
            if (lt < 0) { XmlText(t, i, end, o); break; }
            XmlText(t, i, lt, o);
            i = lt;

            if (At(t, i, "<!--"))
            {
                int k = t.IndexOf("-->", i + 4, end - i - 4, StringComparison.Ordinal);
                int e = k < 0 ? end : k + 3;
                Emit(o, i, e, Tok.Comment); i = e; continue;
            }

            if (At(t, i, "<![CDATA["))
            {
                int k = t.IndexOf("]]>", i + 9, end - i - 9, StringComparison.Ordinal);
                int e = k < 0 ? end : k + 3;
                Emit(o, i, e, Tok.String); i = e; continue;
            }

            if (At(t, i, "<?"))
            {
                int k = t.IndexOf("?>", i + 2, end - i - 2, StringComparison.Ordinal);
                int e = k < 0 ? end : k + 2;
                Emit(o, i, e, Tok.Preproc); i = e; continue;
            }

            if (At(t, i, "<!"))
            {
                int e = t.IndexOf('>', i, end - i);
                e = e < 0 ? end : e + 1;
                Emit(o, i, e, Tok.Preproc); i = e; continue;
            }

            // a tag: <name ...> or </name>
            int j = i + 1;
            bool closing = j < end && t[j] == '/';
            if (closing) j++;
            int nameStart = j;
            while (j < end && (char.IsLetterOrDigit(t[j]) || t[j] == ':' || t[j] == '-' || t[j] == '_' || t[j] == '.')) j++;
            if (j == nameStart) { Emit(o, i, i + 1, Tok.Plain); i++; continue; } // a lone '<'

            string name = t.Substring(nameStart, j - nameStart);
            Emit(o, i, j, Tok.Tag);

            while (j < end && t[j] != '>')
            {
                char c = t[j];
                if (char.IsWhiteSpace(c))
                {
                    int w = j + 1;
                    while (w < end && char.IsWhiteSpace(t[w])) w++;
                    Emit(o, j, w, Tok.Plain); j = w; continue;
                }

                if (c == '/') { Emit(o, j, j + 1, Tok.Tag); j++; continue; }
                if (c == '=') { Emit(o, j, j + 1, Tok.Plain); j++; continue; }
                if (c == '"' || c == '\'')
                {
                    int k = t.IndexOf(c, j + 1, end - j - 1);
                    int e = k < 0 ? end : k + 1;
                    Emit(o, j, e, Tok.AttrValue); j = e; continue;
                }

                int a = j;
                while (a < end && !char.IsWhiteSpace(t[a]) && t[a] != '=' && t[a] != '>' && t[a] != '/' && t[a] != '"' && t[a] != '\'') a++;
                if (a == j) a = j + 1;
                Emit(o, j, a, Tok.Attr); j = a;
            }

            if (j < end) { Emit(o, j, j + 1, Tok.Tag); j++; } // '>'
            i = j;

            // <script> and <style> bodies in HTML are code
            if (html && !closing && (name.Equals("script", StringComparison.OrdinalIgnoreCase) || name.Equals("style", StringComparison.OrdinalIgnoreCase))
                && (i < 2 || t[i - 2] != '/'))
            {
                int close = t.IndexOf("</" + name, i, end - i, StringComparison.OrdinalIgnoreCase);
                int bodyEnd = close < 0 ? end : close;
                if (name.Equals("script", StringComparison.OrdinalIgnoreCase)) Generic(t, i, bodyEnd, JsInHtml, o);
                else Css(t, i, bodyEnd, o);
                i = bodyEnd;
            }
        }
    }

    /// <summary>Text between tags: plain, with &amp;entities; picked out.</summary>
    private static void XmlText(string t, int start, int end, List<CodeSpan> o)
    {
        int i = start;
        while (i < end)
        {
            int amp = t.IndexOf('&', i, end - i);
            if (amp < 0) { Emit(o, i, end, Tok.Plain); return; }
            Emit(o, i, amp, Tok.Plain);
            int j = amp + 1;
            while (j < end && j - amp < 10 && (char.IsLetterOrDigit(t[j]) || t[j] == '#')) j++;
            if (j < end && t[j] == ';' && j > amp + 1) { Emit(o, amp, j + 1, Tok.Number); i = j + 1; }
            else { Emit(o, amp, amp + 1, Tok.Plain); i = amp + 1; }
        }
    }

    // ---------------------------------------------------------------- CSS

    private static void Css(string t, int start, int end, List<CodeSpan> o)
    {
        int i = start, depth = 0;
        while (i < end)
        {
            char c = t[i];
            if (char.IsWhiteSpace(c))
            {
                int j = i + 1;
                while (j < end && char.IsWhiteSpace(t[j])) j++;
                Emit(o, i, j, Tok.Plain); i = j; continue;
            }

            if (c == '/' && i + 1 < end && t[i + 1] == '*')
            {
                int k = t.IndexOf("*/", i + 2, end - i - 2, StringComparison.Ordinal);
                int e = k < 0 ? end : k + 2;
                Emit(o, i, e, Tok.Comment); i = e; continue;
            }

            if (c == '"' || c == '\'')
            {
                int j = i + 1;
                while (j < end && t[j] != c && t[j] != '\n') { if (t[j] == '\\') j++; j++; }
                j = Math.Min(j + 1, end);
                Emit(o, i, j, Tok.String); i = j; continue;
            }

            if (c == '{') { depth++; Emit(o, i, i + 1, Tok.Plain); i++; continue; }
            if (c == '}') { depth = Math.Max(0, depth - 1); Emit(o, i, i + 1, Tok.Plain); i++; continue; }

            if (c == '@')
            {
                int j = i + 1;
                while (j < end && (char.IsLetter(t[j]) || t[j] == '-')) j++;
                Emit(o, i, j, Tok.Keyword); i = j; continue;
            }

            if (c == '#' && depth > 0)
            {
                int j = i + 1;
                while (j < end && Uri.IsHexDigit(t[j])) j++;
                Emit(o, i, j, j > i + 1 ? Tok.Number : Tok.Plain); i = Math.Max(j, i + 1); continue;
            }

            if (char.IsDigit(c) || (c == '.' && depth > 0 && i + 1 < end && char.IsDigit(t[i + 1])))
            {
                int j = i + 1;
                while (j < end && (char.IsLetterOrDigit(t[j]) || t[j] == '.' || t[j] == '%')) j++;
                Emit(o, i, j, Tok.Number); i = j; continue;
            }

            if (char.IsLetter(c) || c == '_' || c == '-' || ((c == '.' || c == '#') && depth == 0 && i + 1 < end && char.IsLetter(t[i + 1])))
            {
                int j = i + 1;
                while (j < end && (char.IsLetterOrDigit(t[j]) || t[j] == '_' || t[j] == '-')) j++;
                int n = j;
                while (n < end && (t[n] == ' ' || t[n] == '\t')) n++;
                Tok kind = depth == 0 ? Tok.Type : (n < end && t[n] == ':' ? Tok.Attr : Tok.Plain);
                Emit(o, i, j, kind); i = j; continue;
            }

            Emit(o, i, i + 1, Tok.Plain); i++;
        }
    }

    // ---------------------------------------------------------------- key/value (yaml, ini, toml, properties)

    private static void KeyValue(string t, List<CodeSpan> o)
    {
        int i = 0;
        while (i < t.Length)
        {
            int e = LineEnd(t, i, t.Length);
            int s = i;
            while (s < e && (t[s] == ' ' || t[s] == '\t')) s++;
            Emit(o, i, s, Tok.Plain);

            if (s < e && (t[s] == '#' || t[s] == ';')) Emit(o, s, e, Tok.Comment);
            else if (s < e && t[s] == '[' && t.IndexOf(']', s, e - s) is int rb and >= 0) { Emit(o, s, rb + 1, Tok.Type); Emit(o, rb + 1, e, Tok.Plain); }
            else
            {
                int p = s;
                if (p + 1 < e && t[p] == '-' && t[p + 1] == ' ') { Emit(o, p, p + 1, Tok.Keyword); p++; }
                int sep = -1;
                bool quoted = false;
                char qc = '\0';
                for (int k = p; k < e; k++)
                {
                    char ch = t[k];
                    if (quoted) { if (ch == qc) quoted = false; continue; }
                    if (ch == '"' || ch == '\'') { quoted = true; qc = ch; continue; }
                    if ((ch == '=' || ch == ':') && (ch == '=' || k + 1 >= e || t[k + 1] == ' ')) { sep = k; break; }
                }

                if (sep > p)
                {
                    int ke = sep;
                    while (ke > p && (t[ke - 1] == ' ' || t[ke - 1] == '\t')) ke--;
                    Emit(o, p, ke, Tok.Attr);
                    Emit(o, ke, sep + 1, Tok.Plain);
                    KeyValueValue(t, sep + 1, e, o);
                }
                else KeyValueValue(t, p, e, o);
            }

            if (e < t.Length) Emit(o, e, e + 1, Tok.Plain);
            i = e + 1;
        }
    }

    private static void KeyValueValue(string t, int start, int end, List<CodeSpan> o)
    {
        int s = start;
        while (s < end && (t[s] == ' ' || t[s] == '\t')) s++;
        Emit(o, start, s, Tok.Plain);
        if (s >= end) return;

        // trailing " # comment"
        int hash = -1;
        bool quoted = false;
        char qc = '\0';
        for (int k = s; k < end; k++)
        {
            char ch = t[k];
            if (quoted) { if (ch == qc) quoted = false; continue; }
            if (ch == '"' || ch == '\'') { quoted = true; qc = ch; continue; }
            if (ch == '#' && (k == s || t[k - 1] == ' ')) { hash = k; break; }
        }

        int ve = hash >= 0 ? hash : end;
        int te = ve;
        while (te > s && (t[te - 1] == ' ' || t[te - 1] == '\t')) te--;
        var v = t.AsSpan(s, te - s);

        Tok kind = Tok.Plain;
        if (v.Length > 0 && (v[0] == '"' || v[0] == '\'')) kind = Tok.String;
        else if (v.Equals("true", StringComparison.OrdinalIgnoreCase) || v.Equals("false", StringComparison.OrdinalIgnoreCase)
                 || v.Equals("null", StringComparison.OrdinalIgnoreCase) || v.Equals("yes", StringComparison.OrdinalIgnoreCase)
                 || v.Equals("no", StringComparison.OrdinalIgnoreCase) || v.Equals("on", StringComparison.OrdinalIgnoreCase)
                 || v.Equals("off", StringComparison.OrdinalIgnoreCase)) kind = Tok.Keyword;
        else if (double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _)) kind = Tok.Number;

        Emit(o, s, te, kind);
        Emit(o, te, ve, Tok.Plain);
        if (hash >= 0) Emit(o, hash, end, Tok.Comment);
    }

    // ---------------------------------------------------------------- Markdown

    private static void Markdown(string t, List<CodeSpan> o)
    {
        int i = 0;
        bool fenced = false;
        while (i < t.Length)
        {
            int e = LineEnd(t, i, t.Length);
            int s = i;
            while (s < e && t[s] == ' ') s++;

            if (At(t, s, "```") || At(t, s, "~~~")) { fenced = !fenced; Emit(o, i, e, Tok.Comment); }
            else if (fenced) Emit(o, i, e, Tok.String);
            else if (s < e && t[s] == '#') Emit(o, i, e, Tok.Heading);
            else if (s < e && t[s] == '>') Emit(o, i, e, Tok.Comment);
            else
            {
                int p = s;
                // list marker: "- ", "* ", "+ " or "1. "
                if (p + 1 < e && (t[p] == '-' || t[p] == '*' || t[p] == '+') && t[p + 1] == ' ') { Emit(o, i, p, Tok.Plain); Emit(o, p, p + 1, Tok.Keyword); p++; }
                else
                {
                    int d = p;
                    while (d < e && char.IsDigit(t[d])) d++;
                    if (d > p && d + 1 < e && t[d] == '.' && t[d + 1] == ' ') { Emit(o, i, p, Tok.Plain); Emit(o, p, d + 1, Tok.Keyword); p = d + 1; }
                    else p = i;
                }

                // inline `code`
                int k = p;
                while (k < e)
                {
                    int b = t.IndexOf('`', k, e - k);
                    if (b < 0) { Emit(o, k, e, Tok.Plain); break; }
                    int b2 = t.IndexOf('`', b + 1, e - b - 1);
                    if (b2 < 0) { Emit(o, k, e, Tok.Plain); break; }
                    Emit(o, k, b, Tok.Plain);
                    Emit(o, b, b2 + 1, Tok.String);
                    k = b2 + 1;
                }
            }

            if (e < t.Length) Emit(o, e, e + 1, Tok.Plain);
            i = e + 1;
        }
    }
}
