using System.Text.Json;
using System.Text.Json.Nodes;

namespace TaskDeck;

// 文件放在哪。真实数据在 %APPDATA%\TaskDeck\；带 TASKDECK_SUPPORT_DIR 时全部改到那个文件夹（测试、自检用）。
static class Paths
{
    static string? supportDirError;
    public static string SupportDir { get; } = ResolveSupportDir(out supportDirError);

    // TASKDECK_SUPPORT_DIR 写得不像路径时的原因（门禁据此拒绝运行）。
    public static string? SupportDirError => supportDirError;

    // 真正按测试文件夹运行：设了 TASKDECK_SUPPORT_DIR、路径有效，而且和真实数据文件夹无关（不是它、不在它里面、不是它的上级）。
    public static bool IsTestDir => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TASKDECK_SUPPORT_DIR"))
        && supportDirError == null && !TouchesRealData(SupportDir);

    // 真实数据文件夹：%APPDATA%\TaskDeck（设置、状态，以后的随手记等）和 %LOCALAPPDATA%\TaskDeck（网页组件缓存）。
    public static string RealSupportDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TaskDeck");
    public static string RealLocalDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TaskDeck");

    // 这里只算路径，不建文件夹：要写文件时才建（AtomicFile.Write），离屏出图和门禁检查不会留下空文件夹。
    static string ResolveSupportDir(out string? error)
    {
        error = null;
        var custom = Environment.GetEnvironmentVariable("TASKDECK_SUPPORT_DIR");
        if (string.IsNullOrWhiteSpace(custom)) return RealSupportDir;
        try
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(custom));
            // .NET 8 不认为“C:\a\b:c”这种写法有错（冒号会被当成文件的附加数据流），这里自己挡：
            // 除了盘符那个冒号，路径里不许再有冒号、通配符或非法字符。
            var body = StripLongPrefix(full);
            body = body.Length >= 2 && body[1] == ':' ? body[2..] : body;
            if (body.IndexOfAny(new[] { ':', '*', '?', '"', '<', '>', '|' }) >= 0 || body.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            { error = "路径里有不允许的字符"; return custom; }
            return full;
        }
        catch (Exception ex) { error = ex.Message; return custom; }
    }

    // 这个文件夹和真实数据文件夹是不是同一个、在它里面，或者是它的上级。比较前先换成系统认定的最终路径
    // （去掉长路径前缀、展开短文件名、跟随链接和目录联接），换个写法绕不过去。
    public static bool TouchesRealData(string folder)
    {
        string given;
        try { given = Canonical(folder); } catch { return true; }   // 看不懂的路径一律当成危险
        foreach (var real in new[] { RealSupportDir, RealLocalDir })
        {
            var r = Canonical(real);
            if (given.Equals(r, StringComparison.OrdinalIgnoreCase)
                || given.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || r.StartsWith(given + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    static string Canonical(string path)
    {
        var full = Path.GetFullPath(StripLongPrefix(path));
        // 找到已经存在的那一段，问系统它的最终路径；后面还不存在的部分原样接上。
        string existing = full, rest = "";
        while (!Directory.Exists(existing) && !File.Exists(existing))
        {
            var parent = Path.GetDirectoryName(existing);
            if (parent == null) break;
            rest = rest.Length == 0 ? Path.GetFileName(existing) : Path.Combine(Path.GetFileName(existing), rest);
            existing = parent;
        }
        var final = Native.FinalPath(existing) is string f ? StripLongPrefix(f) : existing;
        var result = rest.Length == 0 ? final : Path.Combine(final, rest);
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(result));
    }

    const string LongPrefix = @"\\?\", UncLongPrefix = @"\\?\UNC\", DevicePrefix = @"\\.\";

    static string StripLongPrefix(string p)
    {
        if (p.StartsWith(UncLongPrefix, StringComparison.OrdinalIgnoreCase)) return @"\\" + p[UncLongPrefix.Length..];
        if (p.StartsWith(LongPrefix) || p.StartsWith(DevicePrefix)) return p[LongPrefix.Length..];
        return p;
    }

    // 程序自带的网页文件（build.ps1 放到 exe 旁边的 web\ 里）。
    public static string WebDir => Path.Combine(AppContext.BaseDirectory, "web");

    // WebView2 的缓存。测试时放进测试文件夹，不和真工卡混用。
    public static string WebViewDataDir => IsTestDir
        ? Path.Combine(SupportDir, "WebView2")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TaskDeck", "WebView2");

    public static string ConfigFile => Path.Combine(SupportDir, "config.json");
    public static string StateFile => Path.Combine(SupportDir, "state.json");
}

// config.json：用户自己的设置，字段和苹果版一样，每一项都可以不填。
sealed class Config
{
    public string? OperatorName { get; set; }
    public string? AvatarPath { get; set; }
    public string? StatusFile { get; set; }
    public string? FullPageUrl { get; set; }
    public double? Width { get; set; }
    public string? AiEngine { get; set; }       // claude / codex / kimi / deepseek / grok
    public bool? SetupDone { get; set; }
    public string? MailAccount { get; set; }
    public string? MailMode { get; set; }       // all 每封都提醒 / important AI 先读、重要的才提醒
    public string? RecapLanguage { get; set; }  // 录音里说的语言，转文字时用；不填是 zh
    public string? Skin { get; set; }           // apple（默认）/ eva / loopy / 自己做的皮肤的文件名
    // 录音转出文字后要不要用 claude 写总结（会把文字发给 Anthropic）。默认关（REQ-18）。Windows 版加的设置。
    public bool? SummaryEnabled { get; set; }
    // 什么时候打开的“总结”：只总结这以后的小时，以前只转了文字的不补发。
    public string? SummaryEnabledAt { get; set; }

    // 这个版本不认识的字段（比如苹果版的 height）原样留着，改名字、头像时不会把它们抹掉。
    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }

    // 设置文件存在但读不懂（手改时写坏了）。这时不许保存，免得把里面的其他设置整份抹掉。
    [System.Text.Json.Serialization.JsonIgnore]
    public string? LoadProblem { get; private set; }

    static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    // 读和写是同一个文件：带 TASKDECK_CONFIG 时就是那个文件（照苹果版；这个开关在门禁名单里，必须同时带临时数据文件夹）。
    public static string FilePath => Environment.GetEnvironmentVariable("TASKDECK_CONFIG") is { Length: > 0 } custom ? custom : Paths.ConfigFile;

    public static Config Load()
    {
        var file = FilePath;
        if (!File.Exists(file)) return new Config();
        try { return JsonSerializer.Deserialize<Config>(File.ReadAllText(file), Options) ?? new Config(); }
        catch (Exception ex) { return new Config { LoadProblem = $"设置文件 {file} 格式不对（{ex.GetType().Name}），先把它改好或删掉" }; }
    }

    public void Save()
    {
        if (LoadProblem != null) throw new InvalidOperationException(LoadProblem);
        AtomicFile.Write(FilePath, JsonSerializer.Serialize(this, Options));
    }
}

// state.json：程序自己记的东西（窗口位置、是否钉住、“管理任务列表”里隐藏的任务）。
sealed class DeckState
{
    public double? X { get; set; }
    public double? Top { get; set; }
    public bool Pinned { get; set; }
    public List<string> HiddenTasks { get; set; } = new();
    public bool Welcomed { get; set; }
    public string? Microphone { get; set; }   // 录音用的麦克风名字；空着是系统默认   // 引导页弹过了（不管当时按的是哪个按钮）

    static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, WriteIndented = true };

    public static DeckState Load()
    {
        try { return JsonSerializer.Deserialize<DeckState>(File.ReadAllText(Paths.StateFile), Options) ?? new DeckState(); }
        catch { return new DeckState(); }
    }

    public void Save() => AtomicFile.Write(Paths.StateFile, JsonSerializer.Serialize(this, Options));
}

static class AtomicFile
{
    // 先写临时文件再替换，写到一半断电也不会把原文件弄坏。
    public static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        // 写完先落到磁盘再替换：断电时不会留下一个长度对、内容却是空的文件（加密的随手记坏了就再也打不开）。
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            var bytes = new System.Text.UTF8Encoding(false).GetBytes(text);
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(true);
        }
        File.Move(temp, path, true);
    }
}

static class Json
{
    // 把一段 JSON 文本检查一遍再交给网页：不是合法 JSON 就不推，免得把坏内容当脚本执行。
    public static string? Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try { return JsonNode.Parse(text)?.ToJsonString(); }
        catch { return null; }
    }

    public static string Str(string text) => JsonSerializer.Serialize(text);
}
