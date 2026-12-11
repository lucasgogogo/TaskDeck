using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TaskDeck;

// 随手记（REQ-20、REQ-21）。照苹果版（main.swift 329~385、1276~1687）：
//   一块“草稿”加最多 9 条起了名字的随手记；不加密码存明文 memos.json，加了密码整份加密存 notebook.enc（就是 PRD 里的“密码本”）。
//   加密：AES-256-GCM，钥匙由密码经 PBKDF2-HMAC-SHA256 推 20 万轮得出；密码不保存在任何地方。
//   文件格式和苹果版一样，两边的文件可以互相打开。
// 粗体：苹果版另存一份 RTF；Windows 版存一份 HTML（draft_html / html，只留粗体和换行）。苹果版的 RTF 原样保留，
// 文字没改过就照旧写回去，苹果版那边的粗体不会丢。两种格式都是“文字一致才用”，文字为准。
static class Memo
{
    public const int Limit = 9;
    public const int NameLimit = 20;

    public sealed class Note
    {
        public string Name = "";
        public string Text = "";
        public string? Html;
        public string? Rtf;
        public string? RtfText;   // 读进来时 Rtf 对应的文字；文字变了就不再写回 Rtf
    }

    public sealed class Doc
    {
        public Note Draft = new();
        public List<Note> Notes = new();
    }

    public static string PlainFile => Path.Combine(Paths.SupportDir, "memos.json");
    public static string LegacyFile => Path.Combine(Paths.SupportDir, "memo.txt");
    public static string EncryptedFile => Environment.GetEnvironmentVariable("TASKDECK_NOTEBOOK") is { Length: > 0 } custom ? custom : Path.Combine(Paths.SupportDir, "notebook.enc");

    public static bool Locked => File.Exists(EncryptedFile);

    static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // MARK: v2 JSON（键按字母排、不缩进，和苹果版 JSONSerialization .sortedKeys 一样）

    public static string Encode(Doc doc)
    {
        var root = new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["draft"] = Normalize(doc.Draft.Text),
            ["notes"] = doc.Notes.Take(Limit).Select(n =>
            {
                var o = new SortedDictionary<string, object?>(StringComparer.Ordinal) { ["name"] = n.Name, ["text"] = Normalize(n.Text) };
                if (KeepRtf(n) is string rtf) o["rtf"] = rtf;
                if (!string.IsNullOrEmpty(n.Html)) o["html"] = n.Html;
                return o;
            }).ToList(),
            ["v"] = 2,
        };
        if (KeepRtf(doc.Draft) is string draftRtf) root["draft_rtf"] = draftRtf;
        if (!string.IsNullOrEmpty(doc.Draft.Html)) root["draft_html"] = doc.Draft.Html;
        return JsonSerializer.Serialize(root, Compact);
    }

    // 苹果版的 RTF：文字没改过才写回去。
    static string? KeepRtf(Note n) => n.Rtf != null && n.RtfText != null && Normalize(n.Text).TrimEnd('\n') == Normalize(n.RtfText).TrimEnd('\n') ? n.Rtf : null;

    static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    // 是 v2 JSON 就按条读；不是（老密码本、memo.txt 的一段文字）就整段当草稿。
    public static Doc Decode(string text)
    {
        try
        {
            if (JsonNode.Parse(text) is JsonObject root && (int?)root["v"] == 2)
            {
                var doc = new Doc { Draft = new Note { Text = S(root["draft"]) ?? "", Html = S(root["draft_html"]), Rtf = S(root["draft_rtf"]) } };
                doc.Draft.RtfText = doc.Draft.Rtf != null ? doc.Draft.Text : null;
                foreach (var item in (root["notes"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Take(Limit))
                {
                    var n = new Note { Name = S(item["name"]) ?? "", Text = S(item["text"]) ?? "", Html = S(item["html"]), Rtf = S(item["rtf"]) };
                    n.RtfText = n.Rtf != null ? n.Text : null;
                    doc.Notes.Add(n);
                }
                return doc;
            }
        }
        catch { }
        return new Doc { Draft = new Note { Text = text } };
    }

    // 字段不是字符串就当没有（苹果版也是宽松读）。
    static string? S(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    // 读明文：先 memos.json，没有再读老的 memo.txt，都没有就是空。
    // 文件在但读不了（被别的程序占着）返回 null：调用方这次就不能存，免得把它覆盖成空的。
    public static Doc? LoadPlain()
    {
        foreach (var path in new[] { PlainFile, LegacyFile })
        {
            if (!File.Exists(path)) continue;
            try { return Decode(File.ReadAllText(path, Encoding.UTF8)); }
            catch { return null; }
        }
        return new Doc();
    }

    // 存明文。成功后删掉老的 memo.txt（它的内容已经在草稿里了）。
    public static bool SavePlain(Doc doc)
    {
        try
        {
            AtomicFile.Write(PlainFile, Encode(doc));
            try { File.Delete(LegacyFile); } catch { }
            return true;
        }
        catch { return false; }
    }

    // MARK: 加密（照苹果版 Notebook：main.swift 329~385）

    public const int Iterations = 200_000;

    static byte[] Key(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, 32);

    // 整份加密：{"v":1,"salt":base64(16 字节),"iterations":200000,"box":base64(nonce 12 + 密文 + tag 16)}。每次保存换新的 salt 和 nonce。
    public static string Seal(string plaintext, string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var key = Key(password, salt, Iterations);
        var plain = Encoding.UTF8.GetBytes(plaintext);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(key, 16)) aes.Encrypt(nonce, plain, cipher, tag);
        CryptographicOperations.ZeroMemory(key);
        var box = new byte[12 + cipher.Length + 16];
        nonce.CopyTo(box, 0); cipher.CopyTo(box, 12); tag.CopyTo(box, 12 + cipher.Length);
        return JsonSerializer.Serialize(new SortedDictionary<string, object>(StringComparer.Ordinal)
        {
            ["box"] = Convert.ToBase64String(box), ["iterations"] = Iterations, ["salt"] = Convert.ToBase64String(salt), ["v"] = 1,
        }, Compact);
    }

    // 密码不对或文件坏了都返回 null。
    public static string? Open(string fileText, string password)
    {
        try
        {
            var root = JsonNode.Parse(fileText) as JsonObject;
            if (root == null || (int?)root["v"] != 1) return null;
            var salt = Convert.FromBase64String((string)root["salt"]!);
            int iterations = (int?)root["iterations"] ?? Iterations;
            if (iterations < 1000 || iterations > 10_000_000) return null;
            var box = Convert.FromBase64String((string)root["box"]!);
            if (box.Length < 28) return null;
            var key = Key(password, salt, iterations);
            var cipher = box.AsSpan(12, box.Length - 28);
            var plain = new byte[cipher.Length];
            using (var aes = new AesGcm(key, 16)) aes.Decrypt(box.AsSpan(0, 12), cipher, box.AsSpan(box.Length - 16), plain);
            CryptographicOperations.ZeroMemory(key);
            return Encoding.UTF8.GetString(plain);
        }
        catch { return null; }
    }

    public static Doc? LoadEncrypted(string password)
    {
        try { return Open(File.ReadAllText(EncryptedFile), password) is string text ? Decode(text) : null; }
        catch { return null; }
    }

    public static bool SaveEncrypted(Doc doc, string password)
    {
        try { AtomicFile.Write(EncryptedFile, Seal(Encode(doc), password)); return true; }
        catch { return false; }
    }

    // 加密码：写好加密文件后才删明文文件。返回 null 成功；"failed" 没加上（原来的没动）；其他文字是加上了但有要提醒的事。
    public static string? AddPassword(Doc doc, string password)
    {
        if (!SaveEncrypted(doc, password)) return "failed";
        var left = new List<string>();
        foreach (var path in new[] { PlainFile, PlainFile + ".tmp", LegacyFile })
            try { if (File.Exists(path)) File.Delete(path); } catch { left.Add(path); }
        return left.Count == 0 ? null : "密码加上了，但这些明文文件删不掉（可能被别的程序占着），请手动删掉：" + string.Join("、", left);
    }

    // 去掉密码：写好明文文件后才删加密文件。删不掉加密文件就把刚写的明文也删掉，回到加密的样子。
    public static string? RemovePassword(Doc doc)
    {
        if (!SavePlain(doc)) return "failed";
        try { File.Delete(EncryptedFile); return null; }
        catch
        {
            try { File.Delete(PlainFile); } catch { }
            return "failed";
        }
    }

    // 自测（照苹果版 --notebook-selftest，外加几项）：只在给的文件夹里写文件。
    public static bool SelfTest(string directory, Action<string> print)
    {
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, "selftest-notebook.enc");
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(8));
        const string secret = "自测：这一行只能在解锁后看到 0451";
        var doc = new Doc { Draft = new Note { Text = secret }, Notes = { new Note { Name = "标签", Text = "第二条\n两行", Html = "<b>第二</b>条<br>两行" } } };
        File.WriteAllText(file, Seal(Encode(doc), password));
        var raw = File.ReadAllText(file);
        bool right = Open(raw, password) is string t && Decode(t) is Doc back && back.Draft.Text == secret && back.Notes.Count == 1 && back.Notes[0].Text == "第二条\n两行" && back.Notes[0].Html == "<b>第二</b>条<br>两行";
        bool wrong = Open(raw, password + "x") == null;
        bool plaintext = !raw.Contains("0451") && !raw.Contains(password) && !raw.Contains("标签");
        // 改掉密文里的一个字节，必须打不开（GCM 的 tag 能发现篡改）。
        var tampered = JsonNode.Parse(raw)!.AsObject();
        var box = Convert.FromBase64String((string)tampered["box"]!); box[14] ^= 1; tampered["box"] = Convert.ToBase64String(box);
        bool tamper = Open(tampered.ToJsonString(), password) == null;
        // 苹果版的样子：键、轮数、长度。
        var parsed = JsonNode.Parse(raw)!.AsObject();
        bool format = (int?)parsed["v"] == 1 && (int?)parsed["iterations"] == 200000 && Convert.FromBase64String((string)parsed["salt"]!).Length == 16
            && Convert.FromBase64String((string)parsed["box"]!).Length == 12 + Encoding.UTF8.GetByteCount(Encode(doc)) + 16;
        // 两次保存同一内容，salt 和密文都不一样。
        bool fresh = Seal("x", password) != Seal("x", password);
        // 苹果版写的 RTF：文字没改就原样写回；改了就丢掉 RTF。
        var mac = Decode("{\"draft\":\"a\",\"draft_rtf\":\"UlRG\",\"notes\":[],\"v\":2}");
        bool rtfKept = Encode(mac).Contains("\"draft_rtf\":\"UlRG\"");
        mac.Draft.Text = "b";
        bool rtfDropped = !Encode(mac).Contains("draft_rtf");
        bool legacy = Decode("老密码本的一段字").Draft.Text == "老密码本的一段字";
        print($"right_password_opens={right.ToString().ToLower()} wrong_password_rejected={wrong.ToString().ToLower()} plaintext_not_on_disk={plaintext.ToString().ToLower()} tamper_rejected={tamper.ToString().ToLower()} mac_format={format.ToString().ToLower()} fresh_salt={fresh.ToString().ToLower()} rtf_kept={rtfKept.ToString().ToLower()} rtf_dropped={rtfDropped.ToString().ToLower()} legacy_text={legacy.ToString().ToLower()}");
        try { File.Delete(file); } catch { }
        return right && wrong && plaintext && tamper && format && fresh && rtfKept && rtfDropped && legacy;
    }
}
