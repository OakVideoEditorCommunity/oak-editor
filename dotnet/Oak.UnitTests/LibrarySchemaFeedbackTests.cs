using Oak.Application;
using Quercus;
using Xunit;

namespace Oak.UnitTests;

public sealed class LibrarySchemaFeedbackTests
{
    private const string Key = "ui.LibraryCommands.remote_library_schema_incompatible";
    private static readonly string[] RepoCodes = ["de", "en-US", "es", "fr", "ja", "pt", "ru", "zh-CN"];

    /// <summary>Preserve schema mismatch across the worker boundary.</summary>
    [Fact]
    public void SchemaFailureUsesItsOwnSubprocessExitCode()
    {
        // Unix exit statuses are 8-bit; SchemaCode itself could not survive the
        // library worker, so it travels as a dedicated exit code instead.
        Assert.Equal(-100010, LibrarySchemaFeedback.SchemaCode);
        Assert.Equal(4, LibrarySchemaFeedback.SchemaExitCode);
        Assert.InRange(LibrarySchemaFeedback.SchemaExitCode, 2, 255);
        Assert.DoesNotContain(LibrarySchemaFeedback.SchemaExitCode,
            new[] { 0, 1, LibraryDeleteFeedback.LockedExitCode, LibraryDeleteFeedback.StaleExitCode });
    }

    /// <summary>Avoid mislabeling unrelated database errors.</summary>
    [Fact]
    public void OnlyTheSchemaCodeClassifiesAsSchemaFailure()
    {
        Assert.True(LibrarySchemaFeedback.IsSchemaFailure(
            new LibraryOperationException(LibrarySchemaFeedback.SchemaCode, "engine schema check")));
        // Network, authentication and lease errors must not be mistaken for an
        // uninitialized or incompatible schema.
        foreach (int code in new[] { -100001, -100002, -100003, -100007, -99999, 0, 1 })
            Assert.False(LibrarySchemaFeedback.IsSchemaFailure(new LibraryOperationException(code, "other")));
        Assert.Throws<ArgumentNullException>(() => LibrarySchemaFeedback.IsSchemaFailure(null!));
    }

    /// <summary>Exclude connection credentials from schema diagnostics.</summary>
    [Fact]
    public void NativeSchemaErrorTravelsWithoutTheConnectionString()
    {
        const string secret = "quercusdb+pg://user:topsecret@db.internal:5432/proj";
        var error = new LibraryOperationException(LibrarySchemaFeedback.SchemaCode,
            $"Cannot list projects ({LibrarySchemaFeedback.SchemaCode}) at {secret}");
        Assert.IsAssignableFrom<IOException>(error);
        Assert.Equal(LibrarySchemaFeedback.SchemaCode, error.Code);
        Assert.DoesNotContain("topsecret", error.Message);
        Assert.DoesNotContain("db.internal", error.Message);
        Assert.DoesNotContain("quercusdb", error.Message);
    }

    /// <summary>Require complete schema guidance in every language.</summary>
    [Fact]
    public void EveryBundledPackLocalizesTheSchemaMessageWithoutPlaceholders()
    {
        string source = RepoI18nDirectory();
        string english = new LanguagePacks([source], "en-US").Get(Key, "");
        Assert.Contains("Contact your administrator", english);
        foreach (string code in RepoCodes)
        {
            string text = new LanguagePacks([source], code).Get(Key, "");
            Assert.False(string.IsNullOrWhiteSpace(text), $"{code} is missing {Key}");
            Assert.DoesNotContain("{", text);
            if (code != "en-US") Assert.NotEqual(english, text);
        }
        string chinese = new LanguagePacks([source], "zh-CN").Get(Key, "");
        Assert.Contains("尚未初始化", chinese);
        Assert.Contains("联系管理员", chinese);
    }

    /// <summary>Locate bundled translations for the schema check.</summary>
    private static string RepoI18nDirectory()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "assets", "i18n");
            if (Directory.Exists(candidate) && File.Exists(Path.Combine(dir.FullName, "Oak.sln")))
                return candidate;
        }
        throw new InvalidOperationException("Repository assets/i18n directory not found");
    }
}
