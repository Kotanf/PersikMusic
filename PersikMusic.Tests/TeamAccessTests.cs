extern alias server;

using Microsoft.Extensions.Configuration;
using server::PersikMusic.Api.Services;

namespace PersikMusic.Tests;

[TestClass]
public sealed class TeamAccessTests
{
    [TestMethod]
    public void EmptyConfigurationDeniesMembershipAndRegistration()
    {
        var access = new TeamAccess(new ConfigurationBuilder().Build());
        Assert.IsFalse(access.Contains("member"));
        Assert.IsFalse(access.CanRegister("member", new string('a', 36)));
    }

    [TestMethod]
    public void InviteWorksOnlyForAnAllowlistedAccountAndTheConfiguredCode()
    {
        var code = new string('b', 40);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:AllowedUsers:0"] = "member",
            ["Auth:RegistrationCode"] = code
        }).Build();
        var access = new TeamAccess(config);

        Assert.IsTrue(access.Contains("Member"));
        Assert.IsTrue(access.CanRegister("member", code));
        Assert.IsFalse(access.CanRegister("outsider", code));
        Assert.IsFalse(access.CanRegister("member", new string('x', 40)));
    }
}
