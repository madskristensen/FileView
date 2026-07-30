using System.Text;
using System.Text.RegularExpressions;

namespace FileView.Services
{
    /// <summary>
    /// Interprets a search query. Plain text is a substring match on the name, while queries
    /// containing <c>*</c>, <c>?</c> or a path separator are treated as globs.
    /// </summary>
    internal sealed class SearchPattern
    {
        private static readonly char[] WildcardChars = { '*', '?' };
        private static readonly char[] SeparatorChars = { '/', '\\' };

        private readonly string _text;
        private readonly Regex? _regex;
        private readonly bool _matchPath;
        private readonly StringComparison _comparison;

        private SearchPattern(string text, Regex? regex, bool matchPath, StringComparison comparison)
        {
            _text = text;
            _regex = regex;
            _matchPath = matchPath;
            _comparison = comparison;
        }

        /// <summary>
        /// True when the query targets the path relative to the root instead of just the name.
        /// </summary>
        public bool MatchesPath => _matchPath;

        public static SearchPattern Create(string query, bool matchCase)
        {
            string text = (query ?? string.Empty).Trim();

            StringComparison comparison = matchCase
                ? StringComparison.Ordinal
                : StringComparison.OrdinalIgnoreCase;

            bool hasWildcard = text.IndexOfAny(WildcardChars) >= 0;
            bool hasSeparator = text.IndexOfAny(SeparatorChars) >= 0;

            if (!hasWildcard)
            {
                // "src/deep" filters on the relative path, anything else on the name alone.
                return new SearchPattern(hasSeparator ? Normalize(text) : text, null, hasSeparator, comparison);
            }

            Regex? regex = TryBuildRegex(text, hasSeparator, matchCase);

            if (regex is null)
            {
                return new SearchPattern(text, null, matchPath: false, comparison);
            }

            return new SearchPattern(text, regex, hasSeparator, comparison);
        }

        /// <summary>
        /// Matches an entry. <paramref name="relativePath"/> is the path below the search root
        /// using forward slashes.
        /// </summary>
        public bool IsMatch(string name, string relativePath)
        {
            string candidate = _matchPath ? relativePath : name;

            if (string.IsNullOrEmpty(candidate))
            {
                return false;
            }

            if (_regex != null)
            {
                return _regex.IsMatch(candidate);
            }

            return candidate.IndexOf(_text, _comparison) >= 0;
        }

        private static Regex? TryBuildRegex(string pattern, bool matchPath, bool matchCase)
        {
            try
            {
                RegexOptions options = RegexOptions.CultureInvariant;

                if (!matchCase)
                {
                    options |= RegexOptions.IgnoreCase;
                }

                return new Regex(Translate(Normalize(pattern), matchPath), options);
            }
            catch (Exception ex)
            {
                ex.LogError();
                return null;
            }
        }

        private static string Normalize(string pattern) => pattern.Replace('\\', '/');

        /// <summary>
        /// Converts a glob to an anchored regular expression. In path mode <c>*</c> stays within a
        /// single segment and <c>**</c> crosses folder boundaries.
        /// </summary>
        private static string Translate(string pattern, bool matchPath)
        {
            string anySegment = matchPath ? "[^/]*" : ".*";
            string anyChar = matchPath ? "[^/]" : ".";

            var builder = new StringBuilder("^");

            for (int i = 0; i < pattern.Length; i++)
            {
                char c = pattern[i];

                if (c == '*')
                {
                    if (matchPath && i + 1 < pattern.Length && pattern[i + 1] == '*')
                    {
                        i++;

                        // "**/" also matches zero folders so "**/*.cs" finds files in the root.
                        if (i + 1 < pattern.Length && pattern[i + 1] == '/')
                        {
                            i++;
                            builder.Append("(?:.*/)?");
                        }
                        else
                        {
                            builder.Append(".*");
                        }
                    }
                    else
                    {
                        builder.Append(anySegment);
                    }
                }
                else if (c == '?')
                {
                    builder.Append(anyChar);
                }
                else
                {
                    builder.Append(Regex.Escape(c.ToString()));
                }
            }

            builder.Append("$");
            return builder.ToString();
        }
    }
}
