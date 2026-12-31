using System.Text;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.CodeOperations
{
    /// <summary>
    /// Formats/beautifies compressed or minified code by adding proper indentation,
    /// line breaks, and spacing. The opposite of CodeCompressor.
    /// Supports both GSC scripts (semicolon-based) and arena/cfg files (key-value based).
    /// </summary>
    public static class CodeFormatter
    {
        private const string IndentString = "\t";

        /// <summary>
        /// Formats the given code with proper indentation and line breaks.
        /// Auto-detects format: GSC (has semicolons) vs Arena/Config (key "value" pairs).
        /// </summary>
        /// <param name="code">The compressed or unformatted code.</param>
        /// <returns>Properly formatted code with indentation and line breaks.</returns>
        public static string FormatCode(string code)
        {
            if (string.IsNullOrWhiteSpace(code))
                return code;

            // Normalize line endings
            code = code.Replace("\r\n", "\n").Replace("\r", "\n").Trim();

            // Detect format: if code has semicolons outside of strings, it's likely GSC
            // If it has pattern like: keyword"value" or keyword "value", it's arena/config format
            bool isGscFormat = ContainsSemicolonsOutsideStrings(code);

            if (isGscFormat)
            {
                return GscFormatter.Format(code);
            }
            else
            {
                return FormatArenaConfigCode(code);
            }
        }

        /// <summary>
        /// Checks if the code contains semicolons outside of string literals.
        /// </summary>
        private static bool ContainsSemicolonsOutsideStrings(string code)
        {
            bool inString = false;
            char stringChar = '\0';

            for (int i = 0; i < code.Length; i++)
            {
                char c = code[i];
                char prev = i > 0 ? code[i - 1] : '\0';

                if ((c == '"' || c == '\'') && prev != '\\')
                {
                    if (!inString)
                    {
                        inString = true;
                        stringChar = c;
                    }
                    else if (c == stringChar)
                    {
                        inString = false;
                    }
                }

                if (!inString && c == ';')
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Formats arena/config files that use key "value" pairs.
        /// Each key-value pair goes on its own line, with proper indentation inside braces.
        /// </summary>
        private static string FormatArenaConfigCode(string code)
        {
            var result = new StringBuilder();
            int indentLevel = 0;
            bool inString = false;
            int i = 0;

            while (i < code.Length)
            {
                char c = code[i];
                char prev = i > 0 ? code[i - 1] : '\0';
                char next = i < code.Length - 1 ? code[i + 1] : '\0';

                // Track string state
                if (c == '"' && prev != '\\')
                {
                    inString = !inString;
                    result.Append(c);

                    // After closing quote, check if next non-whitespace is a keyword (letter)
                    if (!inString)
                    {
                        // Look ahead to see what follows
                        int lookAhead = i + 1;
                        while (lookAhead < code.Length && (code[lookAhead] == ' ' || code[lookAhead] == '\t'))
                        {
                            lookAhead++;
                        }

                        // If followed by a letter (start of keyword) or end of content before }, add newline
                        if (lookAhead < code.Length)
                        {
                            char nextNonSpace = code[lookAhead];
                            if (char.IsLetter(nextNonSpace))
                            {
                                // This is another keyword - add newline
                                result.Append('\n');
                                AppendIndent(result, indentLevel);
                            }
                            else if (nextNonSpace == '}')
                            {
                                // Closing brace coming - will be handled below
                            }
                        }
                    }
                    i++;
                    continue;
                }

                // Inside string - just append
                if (inString)
                {
                    result.Append(c);
                    i++;
                    continue;
                }

                // Handle opening brace
                if (c == '{')
                {
                    // Trim trailing whitespace before brace
                    TrimTrailingWhitespace(result);
                    result.Append('\n');
                    AppendIndent(result, indentLevel);
                    result.Append('{');
                    indentLevel++;
                    result.Append('\n');
                    AppendIndent(result, indentLevel);
                    i++;
                    continue;
                }

                // Handle closing brace
                if (c == '}')
                {
                    indentLevel = Math.Max(0, indentLevel - 1);
                    TrimTrailingWhitespace(result);
                    result.Append('\n');
                    AppendIndent(result, indentLevel);
                    result.Append('}');
                    result.Append('\n');
                    // Add blank line between blocks
                    if (next != '\0' && next != '}')
                    {
                        result.Append('\n');
                    }
                    AppendIndent(result, indentLevel);
                    i++;
                    continue;
                }

                // Skip existing newlines and tabs - we control formatting
                if (c == '\n' || c == '\r' || c == '\t')
                {
                    i++;
                    continue;
                }

                // Handle spaces - normalize multiple spaces to tabs for alignment
                if (c == ' ')
                {
                    // Count consecutive spaces
                    int spaceCount = 0;
                    int j = i;
                    while (j < code.Length && code[j] == ' ')
                    {
                        spaceCount++;
                        j++;
                    }

                    // If we just wrote a keyword (last char is letter) and next is quote, use tabs for alignment
                    if (result.Length > 0 && char.IsLetter(result[result.Length - 1]) && j < code.Length && code[j] == '"')
                    {
                        // Add tabs for alignment (arena style)
                        result.Append('\t');
                        if (spaceCount > 4)
                        {
                            result.Append('\t'); // Extra tab for longer keywords
                        }
                    }
                    else if (result.Length > 0 && !char.IsWhiteSpace(result[result.Length - 1]))
                    {
                        // Single space otherwise
                        result.Append(' ');
                    }

                    i = j; // Skip all spaces
                    continue;
                }

                // Default: append character
                result.Append(c);
                i++;
            }

            // Final cleanup
            string formatted = result.ToString().Trim();

            // Remove excessive blank lines
            while (formatted.Contains("\n\n\n"))
            {
                formatted = formatted.Replace("\n\n\n", "\n\n");
            }

            // Remove trailing whitespace from each line
            var lines = formatted.Split('\n');
            formatted = string.Join("\n", lines.Select(line => line.TrimEnd()));

            return formatted;
        }

        private static void AppendIndent(StringBuilder sb, int level)
        {
            for (int i = 0; i < level; i++)
            {
                sb.Append(IndentString);
            }
        }

        private static void TrimTrailingWhitespace(StringBuilder sb)
        {
            while (sb.Length > 0 && (sb[sb.Length - 1] == ' ' || sb[sb.Length - 1] == '\t'))
            {
                sb.Length--;
            }
        }
    }
}
