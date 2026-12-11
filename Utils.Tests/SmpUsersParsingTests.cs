namespace Utils.Tests;

public class SmpUsersParsingTests
{
    // Captured from "smp -users -instance QUIDEL" (lines are 79 chars, CRLF).
    private const string RealOutput =
        "Count Mode       Instance   SM User    Node Name       OS User         ID      \r\n" +
        "----- ---------- ---------- ---------- --------------- --------------- --------\r\n" +
        "    1 Foreground QUIDEL     SYSTEM     DellXPS16       SYSTEM             50500\r\n" +
        "    2 Background QUIDEL     BACKGROUND DellXPS16       SYSTEM             29084\r\n";

    [Fact]
    public void RealOutput_ReturnsForegroundPidFromIdColumn()
    {
        // pidExists=false proves the fixed-width column is used, not the regex fallback.
        HashSet<int> pids = SmpUsersClient.ParseActivePids(RealOutput, _ => false);

        Assert.Equal(new HashSet<int> { 50500 }, pids);
    }

    [Fact]
    public void CountColumn_IsNotMistakenForPid()
    {
        string line = "   12 Foreground QUIDEL     SYSTEM     DellXPS16       SYSTEM             50500";

        Assert.Equal(50500, SmpUsersClient.ExtractPidFromLine(line, _ => true));
    }

    [Fact]
    public void NonForegroundLines_AreIgnored()
    {
        HashSet<int> pids = SmpUsersClient.ParseActivePids(RealOutput, _ => true);

        Assert.DoesNotContain(29084, pids);
    }

    [Fact]
    public void ShortLine_FallsBackToLastNumberThatIsALivePid()
    {
        Assert.Equal(9876, SmpUsersClient.ExtractPidFromLine("12 Foreground 9876 34", p => p == 9876));
        Assert.Equal(34, SmpUsersClient.ExtractPidFromLine("12 Foreground 9876 34", _ => true));
    }

    [Fact]
    public void ShortLine_WithNoLivePid_ReturnsZero()
    {
        Assert.Equal(0, SmpUsersClient.ExtractPidFromLine("USER1 Foreground 12 34", _ => false));
    }

    [Fact]
    public void InstanceNameWiderThanColumn_StillParsesIdColumn()
    {
        // Captured from "smp -users -instance CHEVRONAPAC": the 11-char instance name runs into the
        // SM User column with no space, but the later columns stay at the same positions.
        string background = "    1 Background CHEVRONAPACBACKGROUND DellXPS16       SYSTEM             26432";
        string foreground = "    1 Foreground CHEVRONAPACSYSTEM     DellXPS16       SYSTEM             26433";

        Assert.Equal(79, background.Length);
        Assert.Equal(new HashSet<int> { 26433 },
            SmpUsersClient.ParseActivePids(background + "\r\n" + foreground + "\r\n", _ => false));
    }

    [Fact]
    public void NoUsersMessage_ReturnsEmpty()
    {
        Assert.Empty(SmpUsersClient.ParseActivePids("There are no SampleManager users\r\n", _ => true));
    }
}
