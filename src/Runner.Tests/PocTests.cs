using LiveTests.Runner;
using NUnit.Framework;

namespace LiveTests.Runner.Tests;

public class PocTests
{
    [TestCase(null, 30512)]
    [TestCase("", 30512)]
    [TestCase("30513", 30513)]
    public void AVariableThatIsNotSetKeepsTheUsualNumber(string? value, int expected) =>
        Assert.That(Poc.Number("X", value, 30512, 1, 65535), Is.EqualTo(expected));

    [TestCase("RimWorld")]
    [TestCase("RimWorld/RimWorld.app")]
    public void TheWorkshopFolderIsFoundFromTheGamesFolderAndFromTheApp(string game)
    {
        var steam = Path.Combine(Path.GetTempPath(), "steamapps");
        Assert.That(GameInstall.WorkshopBeside(Path.Combine(steam, "common", game)),
            Is.EqualTo(Path.Combine(steam, "workshop", "content", GameInstall.SteamAppId)));
    }

    [TestCase("0")]
    [TestCase("65536")]
    [TestCase("-1")]
    [TestCase("30513 ")]
    [TestCase("port")]
    public void ANumberThatCannotBeUsedIsRefused(string value) =>
        Assert.That(Assert.Throws<SetupException>(() => Poc.Number("X", value, 30512, 1, 65535))!.Message, Does.StartWith("X must be a number"));
}
