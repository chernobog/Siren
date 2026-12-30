using Siren.Core.Config;
using Siren.Core.Tracking;
using Xunit;

namespace Siren.Tests;

public sealed class UltraScouterDictionaryImporterTests : IDisposable
{
    private readonly string tempDir;

    public UltraScouterDictionaryImporterTests()
    {
        tempDir = Path.Combine(Path.GetTempPath(), $"siren-dict-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(tempDir))
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ParsesCommentsTabsSpacesQuotesAndMuteEntries()
    {
        const string content = """"
            # Sample UltraScouter TTS dictionary
            Flare	"Big Fire"
            "Tank Buster" "Swap now"
            MuteOnlySkill
            "Quoted ""Name""" "Spoken"
            """";

        var rules = UltraScouterDictionaryImporter.ParseContent(content);
        Assert.Equal(4, rules.Count);

        Assert.Equal(DictionaryMatchKind.ExactName, rules[0].MatchKind);
        Assert.Equal("Flare", rules[0].Pattern);
        Assert.Equal("Big Fire", rules[0].Replacement);
        Assert.False(rules[0].Mute);

        Assert.Equal("Tank Buster", rules[1].Pattern);
        Assert.Equal("Swap now", rules[1].Replacement);

        Assert.Equal("MuteOnlySkill", rules[2].Pattern);
        Assert.True(rules[2].Mute);
        Assert.Equal(string.Empty, rules[2].Replacement);

        Assert.Equal("Quoted \"Name\"", rules[3].Pattern);
        Assert.Equal("Spoken", rules[3].Replacement);
    }

    [Fact]
    public void Adversarial_RejectsSymlinksAndOversizedFilesAndMissingPaths()
    {
        var realFile = Path.Combine(tempDir, "real.txt");
        File.WriteAllText(realFile, "Flare\tFire\n");

        var linkPath = Path.Combine(tempDir, "link.txt");
        File.CreateSymbolicLink(linkPath, realFile);
        Assert.Throws<UnauthorizedAccessException>(() => UltraScouterDictionaryImporter.ImportFromFile(linkPath));

        var bigFile = Path.Combine(tempDir, "big.txt");
        using (var fs = new FileStream(bigFile, FileMode.CreateNew, FileAccess.Write))
        {
            fs.SetLength(UltraScouterDictionaryImporter.MaxDictionaryFileBytes + 1);
        }
        Assert.Throws<InvalidDataException>(() => UltraScouterDictionaryImporter.ImportFromFile(bigFile));

        var missing = Path.Combine(tempDir, "does-not-exist.txt");
        Assert.Throws<FileNotFoundException>(() => UltraScouterDictionaryImporter.ImportFromFile(missing));
    }
}
