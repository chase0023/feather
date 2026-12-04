using System.IO.Compression;
using Feather.Core;
using Feather.Core.Android;
using Feather.Core.Apk;

var tests = new List<(string Name, Action Body)>();

void Test(string name, Action body) => tests.Add((name, body));
void Equal<T>(T expected, T actual, string what = "value")
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        throw new Exception($"{what}: expected <{expected}>, got <{actual}>.");
    }
}

void True(bool condition, string what)
{
    if (!condition) throw new Exception($"expected {what}.");
}

var repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
var sampleApk = Path.Combine(repo, "testdata", "feather-test.apk");
var temp = Directory.CreateTempSubdirectory("feather-core-tests-").FullName;

Test("Inspect sample APK", () =>
{
    var apk = ApkInspector.Inspect(sampleApk);
    Equal("com.feather.sample", apk.Package, "package");
    Equal("Feather Test", apk.Label, "label");
    Equal(1L, apk.VersionCode, "versionCode");
    Equal("1.0", apk.VersionName, "versionName");
    Equal(24, apk.MinSdk, "minSdk");
    Equal(34, apk.TargetSdk, "targetSdk");
    Equal("com.feather.sample.MainActivity", apk.LaunchActivity, "launch activity");
    Equal(0, apk.NativeAbis.Count, "native ABI count");
    True(apk.FileSize > 0, "file size");
    True(apk.DisplayName == "Feather Test", "display name");
});

Test("Inspect rejects missing file", () =>
{
    var error = Ex.Throws<FeatherException>(() => ApkInspector.Inspect(Path.Combine(temp, "missing.apk")));
    True(error.Message.Contains("no longer exists", StringComparison.OrdinalIgnoreCase), "missing-file message");
});

Test("Inspect rejects empty file", () =>
{
    var path = Path.Combine(temp, "empty.apk");
    File.WriteAllBytes(path, Array.Empty<byte>());
    var error = Ex.Throws<FeatherException>(() => ApkInspector.Inspect(path));
    True(error.Message.Contains("empty", StringComparison.OrdinalIgnoreCase), "empty-file message");
});

Test("Inspect rejects non-ZIP bytes", () =>
{
    var path = Path.Combine(temp, "junk.apk");
    File.WriteAllText(path, "this is not an android package");
    var error = Ex.Throws<FeatherException>(() => ApkInspector.Inspect(path));
    True(error.Message.Contains("not a valid APK", StringComparison.OrdinalIgnoreCase), "junk message");
    True(error.Hint?.Contains("ZIP", StringComparison.OrdinalIgnoreCase) == true, "junk hint");
});

Test("Inspect rejects ZIP without manifest", () =>
{
    var path = Path.Combine(temp, "bundle.apk");
    using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
    {
        using var entry = archive.CreateEntry("classes.dex").Open();
        entry.WriteByte(0x01);
    }

    var error = Ex.Throws<FeatherException>(() => ApkInspector.Inspect(path));
    True(error.Message.Contains("not an Android APK", StringComparison.OrdinalIgnoreCase), "missing-manifest message");
    True(error.Hint?.Contains("AndroidManifest.xml", StringComparison.OrdinalIgnoreCase) == true, "missing-manifest hint");
});

Test("AXML reader decodes the sample manifest", () =>
{
    using var archive = ZipFile.OpenRead(sampleApk);
    var entry = archive.GetEntry("AndroidManifest.xml") ?? throw new Exception("manifest missing");
    using var stream = entry.Open();
    using var memory = new MemoryStream();
    stream.CopyTo(memory);

    var document = AxmlReader.Parse(memory.ToArray());
    Equal("manifest", document.Root.Name, "root name");
    Equal("com.feather.sample", document.Root.Attribute("package")?.StringValue, "package");
    Equal(1, document.Root.Attribute("versionCode")?.IntValue, "versionCode");
    var sdk = document.Root.Children.FirstOrDefault(c => c.Name == "uses-sdk");
    True(sdk is not null, "uses-sdk element");
    Equal(24, sdk!.Attribute("minSdkVersion", AxmlReader.AndroidNamespace)?.IntValue, "minSdk");
});

DeviceInfo Device(int sdk = 36, params string[] abis) =>
    new("emulator-5554", sdk, "16", "sdk_gphone64_x86_64", abis.Length == 0 ? new[] { "x86_64" } : abis, true);

ApkInfo Apk(int minSdk, int targetSdk, params string[] abis) => new()
{
    FilePath = sampleApk,
    FileName = "feather-test.apk",
    FileSize = 8599,
    Package = "com.feather.sample",
    Label = "Feather Test",
    MinSdk = minSdk,
    TargetSdk = targetSdk,
    LaunchActivity = "com.feather.sample.MainActivity",
    NativeAbis = abis
};

Test("AXML parser survives malformed input", () =>
{
    var random = new Random(20261204);
    for (var index = 0; index < 1000; index++)
    {
        var buffer = new byte[random.Next(0, 1024)];
        random.NextBytes(buffer);
        try
        {
            _ = AxmlReader.Parse(buffer);
        }
        catch (FeatherException)
        {
        }
        catch (Exception error)
        {
            throw new Exception($"iteration {index} threw {error.GetType().Name}: {error.Message}");
        }
    }
});

Test("Compatibility accepts the sample APK", () =>
{
    var result = Compatibility.Check(Apk(24, 34), Device());
    True(result.Compatible, "compatible");
    True(result.Error is null, "no error");
    Equal(0, result.Warnings.Count, "warning count");
});

Test("Compatibility rejects a newer minSdk", () =>
{
    var result = Compatibility.Check(Apk(40, 40), Device(36));
    True(!result.Compatible, "incompatible");
    True(result.Error?.Contains("Android", StringComparison.OrdinalIgnoreCase) == true, "error mentions Android");
    True(result.Hint?.Contains("runtime", StringComparison.OrdinalIgnoreCase) == true, "hint mentions runtime");
});

Test("Compatibility rejects ARM-only native code on x86_64", () =>
{
    var result = Compatibility.Check(Apk(24, 34, "arm64-v8a"), Device());
    True(!result.Compatible, "incompatible");
    True(result.Error?.Contains("native code", StringComparison.OrdinalIgnoreCase) == true, "error mentions native code");
    True(result.Hint?.Contains("x86_64", StringComparison.OrdinalIgnoreCase) == true, "hint mentions x86_64");
});

Test("Compatibility accepts ARM64 when the device lists it", () =>
{
    var result = Compatibility.Check(Apk(24, 34, "arm64-v8a"), Device(36, "x86_64", "arm64-v8a"));
    True(result.Compatible, "compatible");
});

Test("Compatibility warns about old targets and permissions", () =>
{
    var apk = Apk(24, 22) with { Permissions = new[] { "android.permission.INTERNET" } };
    var result = Compatibility.Check(apk, Device());
    True(result.Compatible, "compatible");
    Equal(2, result.Warnings.Count, "warning count");
    True(result.Warnings.Any(w => w.Contains("old Android", StringComparison.OrdinalIgnoreCase)), "old target warning");
    True(result.Warnings.Any(w => w.Contains("1 permission", StringComparison.OrdinalIgnoreCase)), "permission warning");
});

var failures = 0;
foreach (var (name, body) in tests)
{
    try
    {
        body();
        Console.WriteLine("PASS  " + name);
    }
    catch (Exception ex)
    {
        failures++;
        Console.WriteLine("FAIL  " + name);
        Console.WriteLine("      " + ex.Message);
    }
}

try { Directory.Delete(temp, recursive: true); } catch { }
Console.WriteLine();
Console.WriteLine($"{tests.Count - failures} passed, {failures} failed.");
return failures == 0 ? 0 : 1;

static class Ex
{
    public static T Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T error) { return error; }
        catch (Exception error) { throw new Exception($"expected {typeof(T).Name}, got {error.GetType().Name}: {error.Message}"); }
        throw new Exception($"expected {typeof(T).Name}, but nothing was thrown.");
    }
}
