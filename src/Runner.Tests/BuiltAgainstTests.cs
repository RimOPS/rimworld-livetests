using System.Security.Cryptography;
using NUnit.Framework;

namespace LiveTests.Runner.Tests;

public class BuiltAgainstTests
{
    private string root = null!;

    [SetUp]
    public void SetUp() => root = Directory.CreateTempSubdirectory("built-against").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(root, recursive: true);

    private ModFolder Mod(string name, string packageId)
    {
        var dir = Path.Combine(root, name);
        Directory.CreateDirectory(Path.Combine(dir, "About"));
        File.WriteAllText(Path.Combine(dir, "About", "About.xml"), $"<ModMetaData><packageId>{packageId}</packageId></ModMetaData>");
        return ModFolder.Read(dir)!;
    }

    private ModFolder Multiplayer(string name, string code)
    {
        var mod = Mod(name, "rwmt.Multiplayer");
        var assemblies = Path.Combine(mod.Path, "1.7", "AssembliesCustom");
        Directory.CreateDirectory(assemblies);
        File.WriteAllText(Path.Combine(assemblies, "Multiplayer.dll"), code);
        return mod;
    }

    // As TestMod.csproj writes it.
    private ModFolder TestMod(string builtAgainst)
    {
        var mod = Mod("testmod", "livetests.testmod");
        var hash = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(builtAgainst)));
        File.WriteAllLines(Path.Combine(mod.Path, BuiltAgainst.FileName), [hash + "  Multiplayer.dll"]);
        return mod;
    }

    [Test]
    public void TheMultiplayerItWasBuiltAgainstIsAccepted() =>
        Assert.That(BuiltAgainst.Check(TestMod("one"), [Mod("other", "a.b"), Multiplayer("mp", "one")]), Is.Null);

    [Test]
    public void AnotherMultiplayerIsAWarningThatNamesBothFolders()
    {
        var testMod = TestMod("one");
        var other = Multiplayer("mp", "two");
        Assert.That(BuiltAgainst.Check(testMod, [other]), Does.Contain(testMod.Path).And.Contain(other.Path).And.Contain("Multiplayer.dll differs"));
        File.Delete(Path.Combine(other.Path, "1.7", "AssembliesCustom", "Multiplayer.dll"));
        Assert.That(BuiltAgainst.Check(testMod, [other]), Does.Contain("is missing"));
    }

    [Test]
    public void ATestModThatDoesNotSayIsOnlyAWarning() =>
        Assert.That(BuiltAgainst.Check(Mod("testmod", "livetests.testmod"), [Multiplayer("mp", "one")]), Does.Contain("does not say"));

    [TestCase("")]
    [TestCase("Multiplayer.dll")]
    public void ADamagedListIsOnlyAWarning(string content)
    {
        var testMod = TestMod("one");
        File.WriteAllText(Path.Combine(testMod.Path, BuiltAgainst.FileName), content);
        Assert.That(BuiltAgainst.Check(testMod, [Multiplayer("mp", "one")]), Does.Contain("damaged"));
    }

    [Test]
    public void TheReportShowsTheWarningBeforeTheCases()
    {
        Report Report(string? warning) => new()
        {
            Name = "Test", RunDir = root, Cases = [new CaseResult("A01", "a case")], Environment = [], Evidence = [], Warning = warning,
        };
        var warned = Report("another Multiplayer");
        Assert.That(warned.Markdown().IndexOf("**Warning:** another Multiplayer", StringComparison.Ordinal),
            Is.Positive.And.LessThan(warned.Markdown().IndexOf("A01", StringComparison.Ordinal)));
        Assert.That((string?)warned.Json()["warning"], Is.EqualTo("another Multiplayer"));
        Assert.That(Report(null).Markdown(), Does.Not.Contain("Warning"));
    }

    [Test]
    public void ASuiteWithoutMultiplayerIsNotChecked() =>
        Assert.That(BuiltAgainst.Check(TestMod("one"), [Mod("other", "a.b")]), Is.Null);
}
