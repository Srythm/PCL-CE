using Microsoft.VisualStudio.TestTools.UnitTesting;
using PCL.Core.Link.Lobby;
using PCL.Core.Link.Scaffolding;
using System;

namespace PCL.Core.Test;

[TestClass]
public class LobbyCodeGenerateTest
{
    [TestMethod]
    public void GeneratedCodesRoundTrip()
    {
        for (var i = 0; i < 1000; i++)
        {
            var generated = LobbyCodeGenerator.Generate();
            Assert.AreEqual(21, generated.FullCode.Length);
            Assert.IsTrue(LobbyCodeGenerator.TryParse(generated.FullCode, out var parsed));
            Assert.IsTrue(generated == parsed);
        }
    }

    [TestMethod]
    public void AliasesAndLowercaseUseCanonicalCredentials()
    {
        Assert.IsTrue(LobbyCodeGenerator.TryParse(" u/7ooo-oooo-oooo-oooo ", out var code));
        Assert.AreEqual("U/7000-0000-0000-0000", code!.FullCode);
        Assert.AreEqual("scaffolding-mc-7000-0000", code.NetworkName);
        Assert.AreEqual("0000-0000", code.NetworkSecret);
        Assert.IsTrue(LobbyCodeGenerator.TryParse("U/i100-0000-0000-0000", out var alias));
        Assert.AreEqual("U/1100-0000-0000-0000", alias!.FullCode);
    }

    [DataTestMethod]
    [DataRow("U/0000-0000-0000-0000")]
    [DataRow("U/ZZZZ-ZZZZ-ZZZZ-ZZZZ")]
    public void AcceptsPayloadBoundaries(string input)
    {
        Assert.IsTrue(LobbyCodeGenerator.TryParse(input, out var code));
        Assert.AreEqual(input, code!.FullCode);
    }

    [DataTestMethod]
    [DataRow((string?)null)]
    [DataRow("")]
    [DataRow("U/1000-0000-0000-0000")]
    [DataRow("U/00000-000-0000-0000")]
    [DataRow("U/0000-0000-0000-000")]
    [DataRow("U/0000-0000-0000-000*")]
    [DataRow("V/0000-0000-0000-0000")]
    [DataRow("U/ſ500-0000-0000-0000")]
    public void RejectsInvalidCodes(string? input)
    {
        Assert.IsFalse(LobbyCodeGenerator.TryParse(input, out var parsed));
        Assert.IsNull(parsed);
    }

    [TestMethod]
    public void LobbyModeSelectionFollowsStartupConfiguration()
    {
        const string upstream = "https://example.invalid";
        Assert.AreEqual(LobbyMode.SelfHosted, LobbyInfoProvider.ResolveMode(null, Array.Empty<string>()));
        Assert.AreEqual(LobbyMode.SelfHosted, LobbyInfoProvider.ResolveMode(null, ["", " "]));
        Assert.AreEqual(LobbyMode.Upstream, LobbyInfoProvider.ResolveMode(null, ["", upstream]));
        Assert.AreEqual(LobbyMode.SelfHosted, LobbyInfoProvider.ResolveMode(" SELF-HOSTED ", [upstream]));
    }
}
