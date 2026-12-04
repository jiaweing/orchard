using System.Xml.Linq;
using Orchard.Core.Settings;

namespace Orchard.Core.Tests;

public class ElevatedStartTaskTests
{
    private const string Sid = "S-1-5-21-1004336348-1177238915-682003330-1001";
    private const string Exe = @"C:\Users\Jo & Al\AppData\Local\Programs\Orchard\Orchard.exe";
    private static readonly XNamespace T = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    private static XDocument Build() => XDocument.Parse(ElevatedStartTask.BuildXml(Exe, Sid));

    [Fact]
    public void DeclaresUtf16ForSchtasks() =>
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"UTF-16\"?>", ElevatedStartTask.BuildXml(Exe, Sid), StringComparison.Ordinal);

    [Fact]
    public void RunsAtThisUsersLogonWithHighestPrivileges()
    {
        XDocument doc = Build();
        XElement trigger = doc.Descendants(T + "LogonTrigger").Single();
        XElement principal = doc.Descendants(T + "Principal").Single();

        Assert.Equal(Sid, trigger.Element(T + "UserId")?.Value);
        Assert.Equal(Sid, principal.Element(T + "UserId")?.Value);
        Assert.Equal("InteractiveToken", principal.Element(T + "LogonType")?.Value);
        Assert.Equal("HighestAvailable", principal.Element(T + "RunLevel")?.Value);
        Assert.Equal("Author", principal.Attribute("id")?.Value);
        Assert.Equal("Author", doc.Descendants(T + "Actions").Single().Attribute("Context")?.Value);
    }

    [Fact]
    public void StartsOrchardInTheTrayWithThePathEscaped()
    {
        XElement exec = Build().Descendants(T + "Exec").Single();

        // XML-escaped in the text, the real path once parsed; no quotes needed in <Command>.
        Assert.Contains("Jo &amp; Al", ElevatedStartTask.BuildXml(Exe, Sid), StringComparison.Ordinal);
        Assert.Equal(Exe, exec.Element(T + "Command")?.Value);
        Assert.Equal("--background", exec.Element(T + "Arguments")?.Value);
        Assert.Equal(@"C:\Users\Jo & Al\AppData\Local\Programs\Orchard", exec.Element(T + "WorkingDirectory")?.Value);
    }

    [Fact]
    public void KeepsRunningOnBatteryAtNormalPriorityAndNeverTwice()
    {
        XElement s = Build().Descendants(T + "Settings").Single();

        Assert.Equal("false", s.Element(T + "DisallowStartIfOnBatteries")?.Value);
        Assert.Equal("false", s.Element(T + "StopIfGoingOnBatteries")?.Value);
        Assert.Equal("PT0S", s.Element(T + "ExecutionTimeLimit")?.Value);
        Assert.Equal("4", s.Element(T + "Priority")?.Value);
        Assert.Equal("IgnoreNew", s.Element(T + "MultipleInstancesPolicy")?.Value);
        Assert.Equal("true", s.Element(T + "AllowStartOnDemand")?.Value);
    }

    [Fact]
    public void ElementsAreInTheOrderTheTaskSchemaRequires()
    {
        // Task Scheduler validates against a sequence schema: RegistrationInfo, Triggers, Principals, Settings, Actions.
        string[] order = Build().Root!.Elements().Select(e => e.Name.LocalName).ToArray();
        Assert.Equal(["RegistrationInfo", "Triggers", "Principals", "Settings", "Actions"], order);
        Assert.Equal("1.2", Build().Root!.Attribute("version")?.Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("C:\\a\"b\\Orchard.exe")]
    public void RejectsUnusablePaths(string path) =>
        Assert.Throws<ArgumentException>(() => ElevatedStartTask.BuildXml(path, Sid));

    [Fact]
    public void SchtasksArgumentsQuoteTheTaskNameAndFile()
    {
        Assert.Equal("/Create /TN \"Orchard start as administrator\" /XML \"C:\\Temp\\x y.xml\" /F", ElevatedStartTask.CreateArguments(@"C:\Temp\x y.xml"));
        Assert.Equal("/Delete /TN \"Orchard start as administrator\" /F", ElevatedStartTask.DeleteArguments());
        Assert.Equal("/Run /TN \"Orchard start as administrator\"", ElevatedStartTask.RunArguments());
        Assert.Equal("/Query /TN \"Orchard start as administrator\"", ElevatedStartTask.QueryArguments());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HelperArgumentsRoundTrip(bool enable)
    {
        string[] args = ElevatedStartTask.HelperArguments(enable, Sid).Split(' ');

        Assert.True(ElevatedStartTask.TryParseHelperArguments(args, 0, out bool parsedEnable, out string parsedSid));
        Assert.Equal(enable, parsedEnable);
        Assert.Equal(Sid, parsedSid);
    }

    [Theory]
    [InlineData("--set-elevated-start")]
    [InlineData("--set-elevated-start on")]
    [InlineData("--set-elevated-start maybe S-1-5-21-1-2-3-1001")]
    [InlineData("--set-elevated-start on Everyone")]
    [InlineData("--set-elevated-start on S-1-5-21-1-2-3-1001;calc")]
    [InlineData("--set-elevated-start off \"S-1-5-21-1-2-3-1001\"")]
    public void HelperRejectsMalformedArguments(string line) =>
        Assert.False(ElevatedStartTask.TryParseHelperArguments(line.Split(' '), 0, out _, out _));

    [Theory]
    [InlineData("S-1-5-21-1004336348-1177238915-682003330-1001", true)]
    [InlineData("S-1-5-18", true)]
    [InlineData("s-1-5-18", false)]
    [InlineData("S-1-5", false)]
    [InlineData("S-1-5-21-1-2-3-1001 ", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void RecognisesSids(string? text, bool expected) => Assert.Equal(expected, ElevatedStartTask.IsSid(text));

    [Fact]
    public void HelperArgumentsRefuseANonSid() =>
        Assert.Throws<ArgumentException>(() => ElevatedStartTask.HelperArguments(true, "Administrators"));
}
