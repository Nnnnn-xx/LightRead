using System.Text;

namespace LightRead.Core.Text;

public sealed record SanitizerOptions
{
    /// <summary>把每段开头自带的两个全角空格去掉，改由排版自己控制首行缩进。</summary>
    public bool StripParagraphIndent { get; init; }
}

/// <summary>
/// 清洗后的正文，外加一张原始下标与显示下标的对照表。
/// 阅读锚点记在原始下标上，所以清洗规则以后怎么改都不会让已存的阅读位置失效。
/// </summary>
public sealed class SanitizedText
{
    private readonly int[] _displayToRaw;
    private readonly int[] _rawToDisplay;

    internal SanitizedText(
        string display,
        IReadOnlyList<string> removedFragments,
        int[] displayToRaw,
        int[] rawToDisplay)
    {
        Display = display;
        RemovedFragments = removedFragments;
        _displayToRaw = displayToRaw;
        _rawToDisplay = rawToDisplay;
    }

    public string Display { get; }

    /// <summary>被剥掉的片段，供调试模式查看。</summary>
    public IReadOnlyList<string> RemovedFragments { get; }

    public int ToRaw(int displayIndex)
    {
        if (_displayToRaw.Length == 0)
        {
            return 0;
        }

        var clamped = Math.Clamp(displayIndex, 0, _displayToRaw.Length - 1);
        return _displayToRaw[clamped];
    }

    public int ToDisplay(int rawIndex)
    {
        if (_rawToDisplay.Length == 0)
        {
            return 0;
        }

        var clamped = Math.Clamp(rawIndex, 0, _rawToDisplay.Length - 1);
        return _rawToDisplay[clamped];
    }
}

/// <summary>
/// 服务端返回的章节正文是纯文本，但句中会残留源站的 HTML 片段（实测有内联的 base64 图片标签）。
/// 这里把标签剥掉、把常见实体解码，同时把对照表留下来。
/// </summary>
public static class TextSanitizer
{
    private static readonly Dictionary<string, string> NamedEntities = new(StringComparer.Ordinal)
    {
        ["amp"] = "&",
        ["lt"] = "<",
        ["gt"] = ">",
        ["quot"] = "\"",
        ["apos"] = "'",
        ["nbsp"] = "\u00a0",
        ["ldquo"] = "\u201c",
        ["rdquo"] = "\u201d",
        ["hellip"] = "\u2026",
        ["mdash"] = "\u2014",
        ["ndash"] = "\u2013",
        ["middot"] = "\u00b7",
        ["times"] = "\u00d7",
        ["copy"] = "\u00a9",
        ["reg"] = "\u00ae",
    };

    public static SanitizedText Sanitize(string raw, SanitizerOptions? options = null)
    {
        options ??= new SanitizerOptions();

        var builder = new StringBuilder(raw.Length);
        var removed = new List<string>();
        var displayToRaw = new List<int>(raw.Length + 1);
        var rawToDisplay = new int[raw.Length + 1];

        var atParagraphStart = true;
        var index = 0;

        while (index < raw.Length)
        {
            var current = raw[index];

            if (atParagraphStart && options.StripParagraphIndent && IsParagraphIndent(current))
            {
                rawToDisplay[index] = builder.Length;
                index++;
                continue;
            }

            if (current == '<' && TryReadTag(raw, index, out var tagEnd))
            {
                removed.Add(raw[index..tagEnd]);
                for (var r = index; r < tagEnd; r++)
                {
                    rawToDisplay[r] = builder.Length;
                }

                index = tagEnd;
                continue;
            }

            if (current == '&' && TryReadEntity(raw, index, out var entityEnd, out var decoded))
            {
                for (var r = index; r < entityEnd; r++)
                {
                    rawToDisplay[r] = builder.Length;
                }

                foreach (var decodedChar in decoded)
                {
                    displayToRaw.Add(index);
                    builder.Append(decodedChar);
                }

                atParagraphStart = false;
                index = entityEnd;
                continue;
            }

            rawToDisplay[index] = builder.Length;
            displayToRaw.Add(index);
            builder.Append(current);
            atParagraphStart = current == '\n';
            index++;
        }

        rawToDisplay[raw.Length] = builder.Length;
        displayToRaw.Add(raw.Length);

        return new SanitizedText(builder.ToString(), removed, displayToRaw.ToArray(), rawToDisplay);
    }

    private static bool IsParagraphIndent(char c) => c is '\u3000' or ' ';

    /// <summary>
    /// 只认形如 &lt;标签 ...&gt; 的片段：尖括号后面必须紧跟字母或斜杠，
    /// 所以"3 &lt; 5"这种普通正文里的尖括号不会被当成标签吃掉。
    /// 没闭合的也一律不当标签。
    /// </summary>
    private static bool TryReadTag(string raw, int start, out int end)
    {
        end = 0;
        var index = start + 1;
        if (index >= raw.Length)
        {
            return false;
        }

        if (raw[index] == '/')
        {
            index++;
        }

        if (index >= raw.Length || !char.IsAsciiLetter(raw[index]))
        {
            return false;
        }

        var quote = '\0';
        while (index < raw.Length)
        {
            var c = raw[index];
            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '>')
            {
                end = index + 1;
                return true;
            }

            index++;
        }

        return false;
    }

    private static bool TryReadEntity(string raw, int start, out int end, out string decoded)
    {
        end = 0;
        decoded = string.Empty;

        var index = start + 1;
        if (index >= raw.Length)
        {
            return false;
        }

        if (raw[index] == '#')
        {
            index++;
            var hexadecimal = index < raw.Length && raw[index] is 'x' or 'X';
            if (hexadecimal)
            {
                index++;
            }

            var digitsStart = index;
            while (index < raw.Length &&
                   (hexadecimal ? Uri.IsHexDigit(raw[index]) : char.IsAsciiDigit(raw[index])))
            {
                index++;
            }

            if (index == digitsStart || index >= raw.Length || raw[index] != ';')
            {
                return false;
            }

            var codePoint = Convert.ToInt32(raw[digitsStart..index], hexadecimal ? 16 : 10);
            if (codePoint is < 0 or > 0x10FFFF)
            {
                return false;
            }

            decoded = char.ConvertFromUtf32(codePoint);
            end = index + 1;
            return true;
        }

        var nameStart = index;
        while (index < raw.Length && char.IsAsciiLetterOrDigit(raw[index]))
        {
            index++;
        }

        if (index == nameStart || index >= raw.Length || raw[index] != ';')
        {
            return false;
        }

        if (!NamedEntities.TryGetValue(raw[nameStart..index], out var value))
        {
            return false;
        }

        decoded = value;
        end = index + 1;
        return true;
    }
}
