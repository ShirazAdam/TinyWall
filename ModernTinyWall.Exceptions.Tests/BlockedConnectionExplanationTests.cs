using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModernTinyWall.TinyWall;

namespace ModernTinyWall.Exceptions.Tests;

[TestClass]
public sealed class BlockedConnectionExplanationTests
{
    [TestMethod]
    public void ReportsObservedEventAndPotentialConflictWithoutClaimingPrecedence()
    {
        var entry = new FirewallLogEntry { AppPath = @"C:\Apps\example.exe", RemoteIp = "192.0.2.1", RemotePort = 443, Direction = RuleDirection.Out };
        var result = BlockedConnectionExplanation.Describe(entry,
        [
            new(System.Guid.NewGuid(), "Example", "Executable", @"c:\apps\EXAMPLE.exe", "Hard block", "", Duration: "Permanent"),
            new(System.Guid.NewGuid(), "All", "Global", "", "Unrestricted", ""),
            new(System.Guid.NewGuid(), "Other", "Executable", @"C:\other.exe", "Other policy", "")
        ]);
        StringAssert.Contains(result, "service reported a blocked connection");
        StringAssert.Contains(result, "192.0.2.1");
        StringAssert.Contains(result, "Possible conflict");
        StringAssert.Contains(result, "precedence have not been established");
        Assert.IsFalse(result.Contains("Other policy"));
    }

    [TestMethod]
    public void PendingAndMissingPathAreNotPresentedAsAnObservedBlockOrMatch()
    {
        var result = BlockedConnectionExplanation.Describe(new FirewallLogEntry { PendingConnectionId = 1 },
        [
            new(System.Guid.NewGuid(), "Missing", "Executable", "", "Hard block", "")
        ]);
        StringAssert.Contains(result, "not a recorded block");
        StringAssert.Contains(result, "None found");
        Assert.IsFalse(result.Contains("Possible conflict"));
    }

    [TestMethod]
    public void ServiceExceptionIsIdentifiedAsOnlyAPossibleMatch()
    {
        var exception = new FirewallExceptionV3(new ServiceSubject(@"C:\Apps\example.exe", "ExampleService"), HardBlockPolicy.Instance);
        var result = BlockedConnectionExplanation.Describe(
            new FirewallLogEntry { AppPath = @"C:\Apps\example.exe" }, [ExceptionDescriptor.CreateRow(exception)]);
        StringAssert.Contains(result, "Service ExampleService");
        StringAssert.Contains(result, "does not establish its service identity");
    }
}
