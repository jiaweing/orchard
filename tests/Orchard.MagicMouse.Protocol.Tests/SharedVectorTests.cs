using System.Globalization;
using Orchard.MagicMouse.Protocol;

namespace Orchard.MagicMouse.Protocol.Tests;

/// <summary>
/// Runs drivers/magicmouse/tests/report-vectors.txt, the vectors the C parser in the Magic Mouse driver
/// (drivers/magicmouse/src/MagicMouseCore.c) is tested against, through the C# parser, so the two stay
/// in step. The file documents how each vector was derived by hand from the published byte layout.
/// </summary>
public class SharedVectorTests
{
    private static readonly string VectorFile = Path.Combine(AppContext.BaseDirectory, "report-vectors.txt");

    public static TheoryData<string, string, string> Vectors()
    {
        var data = new TheoryData<string, string, string>();
        foreach (string raw in File.ReadAllLines(VectorFile))
        {
            if (raw.Length == 0 || raw.StartsWith('#'))
            {
                continue;
            }

            string[] parts = raw.Split('|');
            Assert.Equal(3, parts.Length);
            data.Add(parts[0].Trim(), parts[1].Trim(), parts[2].Trim());
        }

        return data;
    }

    [Fact]
    public void VectorFileIsThereAndNotEmpty() => Assert.True(Vectors().Count >= 25, VectorFile);

    [Theory]
    [MemberData(nameof(Vectors))]
    public void ParserMatchesVector(string name, string hex, string expected)
    {
        byte[] bytes = hex == "-" ? [] : Convert.FromHexString(hex.Replace(" ", "", StringComparison.Ordinal));
        bool ok = MagicMouseReportParser.TryParse(bytes, out var report);

        if (expected == "reject")
        {
            Assert.False(ok, name);
            return;
        }

        Assert.True(ok, name);
        var fields = expected.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("ok", fields[0]);
        var touches = new List<string>();
        foreach (string field in fields.Skip(1))
        {
            int eq = field.IndexOf('=');
            string key = field[..eq], value = field[(eq + 1)..];
            switch (key)
            {
                case "gen":
                    Assert.Equal(value == "1" ? MagicMouseGeneration.MagicMouse1 : MagicMouseGeneration.MagicMouse2, report!.Generation);
                    break;
                case "buttons": Assert.Equal(int.Parse(value, CultureInfo.InvariantCulture), report!.Buttons); break;
                case "dx": Assert.Equal(int.Parse(value, CultureInfo.InvariantCulture), report!.DeltaX); break;
                case "dy": Assert.Equal(int.Parse(value, CultureInfo.InvariantCulture), report!.DeltaY); break;
                case "ts": Assert.Equal(uint.Parse(value, CultureInfo.InvariantCulture), report!.Timestamp); break;
                case "n": Assert.Equal(int.Parse(value, CultureInfo.InvariantCulture), report!.Touches.Count); break;
                case "mt": break; // C-only flag: whether the report had the multitouch header
                case "t": touches.Add(value); break;
                default: Assert.Fail($"{name}: unknown field {key}"); break;
            }
        }

        for (int i = 0; i < touches.Count; i++)
        {
            string[] v = touches[i].Split(',');
            var t = report!.Touches[i];
            Assert.Equal(int.Parse(v[0], CultureInfo.InvariantCulture), t.Id);
            Assert.Equal(int.Parse(v[1], CultureInfo.InvariantCulture), t.X);
            Assert.Equal(int.Parse(v[2], CultureInfo.InvariantCulture), t.Y);
            Assert.Equal(int.Parse(v[3], CultureInfo.InvariantCulture), t.TouchMajor);
            Assert.Equal(int.Parse(v[4], CultureInfo.InvariantCulture), t.TouchMinor);
            Assert.Equal(int.Parse(v[5], CultureInfo.InvariantCulture), t.Size);
            Assert.Equal(int.Parse(v[6], CultureInfo.InvariantCulture), t.Orientation);
            Assert.Equal(Convert.ToByte(v[7], 16), t.State);
        }
    }
}

public class DriverSettingsTests
{
    [Fact]
    public void DefaultsMatchTheDriver()
    {
        var s = MagicMouseDriverSettings.Default;
        Assert.Equal(100, s.ScrollSpeed);
        Assert.False(s.NaturalScrolling);
        Assert.True(s.HorizontalScroll && s.Inertia && s.SwipeNavigation && s.HighResolution);
        Assert.Equal(MagicMouseMiddleClick.Tap, s.MiddleClick);
        Assert.Equal(120, s.WheelResolution);
        Assert.Equal(8, MagicMouseDriverSettings.ValueNames.Count);
    }

    [Fact]
    public void ValuesAreClampedLikeTheDriver()
    {
        var s = MagicMouseDriverSettings.Default;
        Assert.Equal(25, s.With("ScrollSpeed", 5).ScrollSpeed);
        Assert.Equal(400, s.With("scrollspeed", uint.MaxValue).ScrollSpeed);
        Assert.True(s.With("NATURALSCROLLING", 7).NaturalScrolling);
        Assert.Equal(MagicMouseMiddleClick.Click, s.With("MiddleClick", 2).MiddleClick);
        Assert.Equal(MagicMouseMiddleClick.Off, s.With("MiddleClick", 0).MiddleClick);
        Assert.Equal(MagicMouseMiddleClick.Tap, s.With("MiddleClick", 9).MiddleClick);
        Assert.Equal(6, s.With("WheelResolution", 7).WheelResolution);
        Assert.Equal(1, s.With("WheelResolution", 0).WheelResolution);
        Assert.Equal(120, s.With("WheelResolution", 1000).WheelResolution);
        Assert.Equal(15, s.With("WheelResolution", 16).WheelResolution);
        Assert.Same(s, s.With("NoSuchValue", 1));
    }

    [Fact]
    public void ValuesRoundTrip()
    {
        var s = MagicMouseDriverSettings.Default with
        {
            ScrollSpeed = 150, NaturalScrolling = true, MiddleClick = MagicMouseMiddleClick.Click, Inertia = false, WheelResolution = 8,
        };
        var back = MagicMouseDriverSettings.Default;
        foreach (var (name, value) in s.ToValues())
        {
            back = back.With(name, value);
        }

        Assert.Equal(s, back);
        Assert.Equal(MagicMouseDriverSettings.ValueNames.Order(), s.ToValues().Keys.Order());
    }
}
