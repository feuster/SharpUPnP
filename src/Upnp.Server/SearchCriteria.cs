using System.Text;
using Upnp.Core;

namespace Upnp.Server;

/// <summary>A parsed search expression (ContentDirectory:1, 2.5.5).</summary>
public sealed class SearchCriteria
{
    // Both bounds keep a hostile expression from exhausting the stack.
    private const int MaxLength = 1024;
    private const int MaxDepth = 16;

    private static readonly Dictionary<string, Func<DidlObject, string?>> Properties = new(StringComparer.Ordinal)
    {
        ["upnp:class"] = o => o.UpnpClass,
        ["dc:title"] = o => o.Title,
        ["dc:creator"] = o => o.Creator,
        ["upnp:artist"] = o => o.Artist,
        ["upnp:album"] = o => o.Album,
        ["upnp:genre"] = o => o.Genre,
        // No object here is a reference to another one.
        ["@refID"] = _ => null,
    };

    /// <summary>The properties that can be searched, as announced by the service.</summary>
    internal const string Capabilities = "upnp:class,dc:title,dc:creator,upnp:artist,upnp:album,upnp:genre,@refID";

    private readonly Func<DidlObject, bool> _predicate;

    private SearchCriteria(Func<DidlObject, bool> predicate) => _predicate = predicate;

    /// <summary>Whether the object satisfies the expression.</summary>
    public bool Matches(DidlObject candidate) => _predicate(candidate);

    /// <summary>Parses an expression.</summary>
    /// <exception cref="UpnpException">Error 708: not understood, not supported or too complex.</exception>
    public static SearchCriteria Parse(string text)
    {
        if (text.Length > MaxLength) throw Invalid();
        if (text.Trim() == "*") return new(_ => true);
        var parser = new Parser(Tokens(text));
        var predicate = parser.Or(0);
        return parser.AtEnd ? new(predicate) : throw Invalid();
    }

    private static UpnpException Invalid() => new(new(708), "Unsupported or invalid search criteria");

    private readonly record struct Token(string Text, bool Quoted);

    private static List<Token> Tokens(string text)
    {
        var tokens = new List<Token>();
        for (var i = 0; i < text.Length;)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                i++;
            }
            else if (text[i] is '(' or ')')
            {
                tokens.Add(new(text[i++].ToString(), false));
            }
            else if (text[i] == '"')
            {
                var value = new StringBuilder();
                for (i++; i < text.Length && text[i] != '"'; i++)
                {
                    if (text[i] == '\\' && i + 1 < text.Length) i++;
                    value.Append(text[i]);
                }
                if (i++ >= text.Length) throw Invalid();
                tokens.Add(new(value.ToString(), true));
            }
            else
            {
                var start = i;
                while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] is not ('(' or ')' or '"')) i++;
                tokens.Add(new(text[start..i], false));
            }
        }
        return tokens;
    }

    private sealed class Parser(List<Token> tokens)
    {
        private int _next;

        public bool AtEnd => _next == tokens.Count;

        public Func<DidlObject, bool> Or(int depth)
        {
            List<Func<DidlObject, bool>> terms = [And(depth)];
            while (Take("or")) terms.Add(And(depth));
            return o => terms.Exists(t => t(o));
        }

        private Func<DidlObject, bool> And(int depth)
        {
            List<Func<DidlObject, bool>> terms = [Primary(depth)];
            while (Take("and")) terms.Add(Primary(depth));
            return o => terms.TrueForAll(t => t(o));
        }

        private Func<DidlObject, bool> Primary(int depth)
        {
            if (Take("("))
            {
                if (depth == MaxDepth) throw Invalid();
                var inner = Or(depth + 1);
                return Take(")") ? inner : throw Invalid();
            }

            var property = Next(quoted: false);
            if (!Properties.TryGetValue(property, out var read)) throw Invalid();
            var op = Next(quoted: false);
            if (op == "exists")
            {
                var wanted = Next(quoted: false) switch { "true" => true, "false" => false, _ => throw Invalid() };
                return o => read(o) is not null == wanted;
            }

            var value = Next(quoted: true);
            const StringComparison Ignore = StringComparison.OrdinalIgnoreCase;
            // A property the object lacks satisfies no comparison.
            return op switch
            {
                "=" => o => string.Equals(read(o), value, Ignore),
                "!=" => o => read(o) is { } actual && !actual.Equals(value, Ignore),
                "contains" when property != "upnp:class" => o => read(o)?.Contains(value, Ignore) == true,
                "doesNotContain" when property != "upnp:class" =>
                    o => read(o) is { } actual && !actual.Contains(value, Ignore),
                "derivedfrom" when property == "upnp:class" => o => read(o) is { } actual
                    && (actual.Equals(value, Ignore) || actual.StartsWith(value + ".", Ignore)),
                _ => throw Invalid(),
            };
        }

        private bool Take(string word)
        {
            if (AtEnd || tokens[_next].Quoted || tokens[_next].Text != word) return false;
            _next++;
            return true;
        }

        private string Next(bool quoted)
        {
            if (AtEnd || tokens[_next].Quoted != quoted) throw Invalid();
            return tokens[_next++].Text;
        }
    }
}
