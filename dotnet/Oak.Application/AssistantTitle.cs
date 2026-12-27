using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Oak.Application;

public static class AssistantTitle
{
    private const int MaxTextElements = 48;

    private static readonly Regex WorkTitle = new(@"《\s*([^《》\r\n]+?)\s*》", RegexOptions.CultureInvariant);
    private static readonly Regex WhiteSpace = new(@"\s+", RegexOptions.CultureInvariant);
    private static readonly Regex ChineseSpace = new(@"(?<=\p{IsCJKUnifiedIdeographs})\s+(?=\p{IsCJKUnifiedIdeographs})", RegexOptions.CultureInvariant);
    private static readonly Regex Url = new(@"(?:https?|file)://[^\s,，。；;！？!?]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex QuotedPath = new(@"(['""])(?:[A-Za-z]:[\\/]|~?/|\.\./|\./|\\\\).*?\1", RegexOptions.CultureInvariant);
    private static readonly Regex WindowsPath = new(@"(?<![\w])(?:[A-Za-z]:[\\/]|\\\\)[^\s,，。；;！？!?]+", RegexOptions.CultureInvariant);
    private static readonly Regex UnixPath = new(@"(?<![\w])(?:~?/|\.\./|\./)[^\s,，。；;！？!?]+", RegexOptions.CultureInvariant);
    private static readonly Regex Greeting = new(@"^(?:(?:你好|您好|哈喽|嗨|hello|hi there|hi|hey)[\s,，。.!！:：]*)+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ChinesePrefix = new(@"^(?:(?:请问|请帮我|请帮忙|请你|麻烦|劳驾|能否|可否|可不可以|你可以|您能|你能|帮我|帮忙|帮助我|我想要|我想|我要|希望|为我|给我|你帮我|请)[\s,，。.!！:：]*)+", RegexOptions.CultureInvariant);
    private static readonly Regex EnglishPrefix = new(@"^(?:(?:i would like you to|i'd like you to|i want you to|i need you to|could you|can you|would you|will you|help me|please|kindly)[\s,;.!:]+)+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex CourtesySuffix = new(@"(?:\s*[，,。.!！~～]?\s*(?:非常感谢|谢谢你|谢谢您|谢谢|感谢你|感谢您|感谢|辛苦了|thank you|thanks|please)\s*[，,。.!！~～]*)+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly (Regex Pattern, string Label)[] Targets =
    [
        (new Regex("采访快剪", RegexOptions.CultureInvariant), "采访快剪"),
        (new Regex("访谈快剪", RegexOptions.CultureInvariant), "访谈快剪"),
        (new Regex("高光时刻", RegexOptions.CultureInvariant), "高光时刻"),
        (new Regex("精彩片段", RegexOptions.CultureInvariant), "精彩片段"),
        (new Regex("预告片", RegexOptions.CultureInvariant), "预告片"),
        (new Regex("宣传片", RegexOptions.CultureInvariant), "宣传片"),
        (new Regex("纪录片", RegexOptions.CultureInvariant), "纪录片"),
        (new Regex("微电影", RegexOptions.CultureInvariant), "微电影"),
        (new Regex("音乐视频", RegexOptions.CultureInvariant), "音乐视频"),
        (new Regex("片头", RegexOptions.CultureInvariant), "片头"),
        (new Regex("片尾", RegexOptions.CultureInvariant), "片尾"),
        (new Regex("混剪", RegexOptions.CultureInvariant), "混剪"),
        (new Regex("集锦", RegexOptions.CultureInvariant), "集锦"),
        (new Regex("快剪", RegexOptions.CultureInvariant), "快剪"),
        (new Regex("短片", RegexOptions.CultureInvariant), "短片"),
        (new Regex("教程", RegexOptions.CultureInvariant), "教程"),
        (new Regex("访谈", RegexOptions.CultureInvariant), "访谈"),
        (new Regex("采访", RegexOptions.CultureInvariant), "采访"),
        (new Regex("开箱", RegexOptions.CultureInvariant), "开箱"),
        (new Regex("评测", RegexOptions.CultureInvariant), "评测"),
        (new Regex(@"\binterview\s+quick\s+cuts?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "interview quick cut"),
        (new Regex(@"\bhighlight\s+(?:reels?|videos?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "highlight reel"),
        (new Regex(@"\bquick\s+cuts?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "quick cut"),
        (new Regex(@"\bmusic\s+videos?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "music video"),
        (new Regex(@"\bshort\s+films?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "short film"),
        (new Regex(@"\bdocumentar(?:y|ies)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "documentary"),
        (new Regex(@"\btrailers?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "trailer"),
        (new Regex(@"\bteasers?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "teaser"),
        (new Regex(@"\binterviews?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "interview"),
        (new Regex(@"\bpromos?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "promo"),
        (new Regex(@"\b(?:intros?|openings?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "intro"),
        (new Regex(@"\b(?:outros?|end\s+credits)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "outro"),
        (new Regex(@"\bmontages?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "montage"),
        (new Regex(@"\bhighlights?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "highlights"),
        (new Regex(@"\brecaps?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "recap"),
        (new Regex(@"\btutorials?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "tutorial"),
        (new Regex(@"\breviews?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "review"),
        (new Regex(@"\bvlogs?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "vlog")
    ];

    /// <summary>Derive a short conversation title locally from the first request.</summary>
    public static string Summarize(string prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt)) return "剪辑会话";

        string? work = ExtractWorkTitle(prompt);
        List<string> targets = ExtractTargets(prompt);
        string title;
        if (work is not null || targets.Count > 0)
        {
            title = (work ?? string.Empty) + string.Join("·", targets);
        }
        else
        {
            title = CleanFallback(prompt);
            if (title.Length == 0) title = ContainsChinese(prompt) ? "剪辑会话" : "Editing session";
        }
        return Truncate(title, ContainsChinese(title) ? MaxTextElements : 64);
    }

    /// <summary>Prefer a named work from the prompt when it can serve as the conversation title.</summary>
    private static string? ExtractWorkTitle(string prompt)
    {
        foreach (Match match in WorkTitle.Matches(prompt))
        {
            string title = WhiteSpace.Replace(match.Groups[1].Value.Trim(), " ");
            if (title.Length > 0 && !ContainsPath(title)) return $"《{title}》";
        }
        return null;
    }

    /// <summary>Collect editing targets in prompt order while accounting for overlapping matches.</summary>
    private static List<string> ExtractTargets(string prompt)
    {
        List<(int Start, int End, string Label)> matches = [];
        foreach ((Regex pattern, string label) in Targets)
        {
            foreach (Match match in pattern.Matches(prompt))
                matches.Add((match.Index, match.Index + match.Length, label));
        }

        List<(int Start, int End, string Label)> selected = [];
        HashSet<string> labels = new(StringComparer.OrdinalIgnoreCase);
        foreach ((int start, int end, string label) in matches
                     .OrderBy(match => match.Start)
                     .ThenByDescending(match => match.End - match.Start))
        {
            if (selected.Any(match => start < match.End && match.Start < end) || !labels.Add(label)) continue;
            selected.Add((start, end, label));
        }
        return selected.Select(match => match.Label).ToList();
    }

    /// <summary>Remove path-like content before using free text as a title.</summary>
    private static string CleanFallback(string prompt)
    {
        string value = QuotedPath.Replace(prompt, " ");
        value = Url.Replace(value, " ");
        value = WindowsPath.Replace(value, " ");
        value = UnixPath.Replace(value, " ");
        value = WhiteSpace.Replace(value, " ").Trim();
        value = Greeting.Replace(value, string.Empty);
        value = ChinesePrefix.Replace(value, string.Empty);
        value = EnglishPrefix.Replace(value, string.Empty);
        value = CourtesySuffix.Replace(value, string.Empty);
        value = WhiteSpace.Replace(value, " ").Trim();
        value = ChineseSpace.Replace(value, string.Empty);
        return value.Trim(' ', ',', '，', '.', '。', '!', '！', '?', '？', ';', '；', ':', '：');
    }

    /// <summary>Recognize URLs and platform-specific paths that should stay out of titles.</summary>
    private static bool ContainsPath(string value) =>
        Url.IsMatch(value) || WindowsPath.IsMatch(value) || UnixPath.IsMatch(value);

    /// <summary>Choose language-sensitive title handling when the prompt contains Chinese
    /// characters.</summary>
    private static bool ContainsChinese(string value) =>
        value.Any(character => character is >= '\u4e00' and <= '\u9fff');

    /// <summary>Limit the title by text elements so a combining sequence stays intact.</summary>
    private static string Truncate(string value, int limit)
    {
        if (new StringInfo(value).LengthInTextElements <= limit) return value;
        StringBuilder result = new();
        var elements = StringInfo.GetTextElementEnumerator(value);
        int count = 0;
        while (count < limit - 1 && elements.MoveNext())
        {
            result.Append(elements.GetTextElement());
            count++;
        }
        return result.Append('…').ToString();
    }
}
