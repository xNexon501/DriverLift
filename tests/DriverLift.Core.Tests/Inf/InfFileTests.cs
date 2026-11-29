using System.Text;
using DriverLift.Core.Inf;

namespace DriverLift.Core.Tests.Inf;

public class InfFileTests
{
    [Fact]
    public void Parse_ReadsSectionsKeysAndValues()
    {
        var inf = InfFile.Parse("""
            [Version]
            Signature = "$Windows NT$"
            Class=Net

            [Install]
            CopyFiles = Files.Copy, Other.Copy
            AddReg=Reg
            """);

        Assert.True(inf.HasSection("version"));
        Assert.Equal("$Windows NT$", inf.GetEntry("Version", "signature")!.Value(0));
        Assert.Equal(["Files.Copy", "Other.Copy"], inf.GetEntry("Install", "CopyFiles")!.Values);
    }

    [Fact]
    public void Parse_StripsCommentsButNotInsideQuotes()
    {
        var inf = InfFile.Parse("""
            ; header comment
            [S] ; comment after header
            A = value ; trailing
            B = "semi;colon" ; trailing
            """);

        Assert.Equal("value", inf.GetEntry("S", "A")!.Value(0));
        Assert.Equal("semi;colon", inf.GetEntry("S", "B")!.Value(0));
    }

    [Fact]
    public void Parse_UnescapesDoubledQuotesAndKeepsCommasInQuotes()
    {
        var inf = InfFile.Parse("""
            [S]
            A = "Display an ""example"" string", "x,y", , last
            """);

        Assert.Equal(["Display an \"example\" string", "x,y", "", "last"], inf.GetEntry("S", "A")!.Values);
        Assert.Null(inf.GetEntry("S", "A")!.Value(2));
    }

    [Fact]
    public void Parse_JoinsContinuationLines()
    {
        var inf = InfFile.Parse("""
            [S]
            CopyFiles = "SomeDirectory\"\ ; comment
                ,SomeFile
            Next = 1
            """);

        var line = inf.GetEntry("S", "CopyFiles")!;
        Assert.Equal(["SomeDirectory\\", "SomeFile"], line.Values);
        Assert.Equal(2, line.LineNumber);
        Assert.Equal("1", inf.GetEntry("S", "Next")!.Value(0));
    }

    [Fact]
    public void Parse_MergesDuplicateSections()
    {
        var inf = InfFile.Parse("""
            [S]
            A = 1
            [Other]
            [s]
            B = 2
            """);

        Assert.Equal(["A", "B"], inf.GetSection("S").Select(l => l.Key));
    }

    [Fact]
    public void Parse_EntryWithoutEquals_HasNullKey()
    {
        var inf = InfFile.Parse("""
            [Files]
            driver.sys,,,2
            """);

        var line = Assert.Single(inf.GetSection("Files"));
        Assert.Null(line.Key);
        Assert.Equal(["driver.sys", "", "", "2"], line.Values);
    }

    [Fact]
    public void Parse_QuotedSectionName()
    {
        var inf = InfFile.Parse("""
            [";; Std Mfg"]
            A = 1
            """);

        Assert.True(inf.HasSection(";; Std Mfg"));
    }

    [Fact]
    public void Parse_HandlesCrLfAndLoneCr()
    {
        var inf = InfFile.Parse("[S]\r\nA = 1\rB = 2\n");

        Assert.Equal(["A", "B"], inf.GetSection("S").Select(l => l.Key));
    }

    [Fact]
    public void Parse_IgnoresEntriesBeforeFirstSection()
    {
        var inf = InfFile.Parse("Orphan = 1\n[S]\nA = 1\n");

        Assert.Single(inf.GetSection("S"));
    }

    [Fact]
    public void Parse_SectionHeaderWithoutBracket_Throws() =>
        Assert.Throws<InfFormatException>(() => InfFile.Parse("[S\nA = 1\n"));

    [Fact]
    public void Parse_UnterminatedQuote_EndsAtEndOfLine()
    {
        // Real inbox INFs (e.g. usbcciddriver.inf) do this and Windows accepts it.
        var inf = InfFile.Parse("""
            [S]
            ServiceBinary="%12%\UMDF\Driver.dll ; not a comment
            Next = 1
            """);

        Assert.Equal("%12%\\UMDF\\Driver.dll ; not a comment", inf.GetEntry("S", "ServiceBinary")!.Value(0));
        Assert.Equal("1", inf.GetEntry("S", "Next")!.Value(0));
    }

    [Fact]
    public void Expand_SubstitutesStringsAndLiteralPercent()
    {
        var inf = InfFile.Parse("""
            [Strings]
            Contoso = "Contoso, Ltd."
            Desc    = Contoso Network Adapter
            """);

        Assert.Equal("Contoso, Ltd.", inf.Expand("%Contoso%"));
        Assert.Equal("Contoso Network Adapter (x)", inf.Expand("%DESC% (x)"));
        Assert.Equal("%SystemRoot%\\System32", inf.Expand("%%SystemRoot%%\\System32"));
        Assert.Equal("%Undefined%", inf.Expand("%Undefined%"));
        Assert.Equal("50%", inf.Expand("50%"));
    }

    [Fact]
    public void Expand_DoesNotExpandRecursively()
    {
        var inf = InfFile.Parse("""
            [Strings]
            A = "%B%%B%"
            B = "x"
            """);

        Assert.Equal("%B%%B%", inf.Expand("%A%"));
    }

    [Fact]
    public void Strings_PrefersUndecoratedSection()
    {
        var inf = InfFile.Parse("""
            [Strings.0407]
            Name = Deutsch
            [Strings]
            Name = English
            """);

        Assert.Equal("English", inf.Expand("%Name%"));
    }

    [Fact]
    public void Strings_FallsBackToLocalizedSection()
    {
        var inf = InfFile.Parse("""
            [Strings.0409]
            Name = English
            """);

        Assert.Equal("English", inf.Expand("%Name%"));
    }

    [Fact]
    public void Parse_Bytes_DetectsUtf16LeBom()
    {
        byte[] bytes = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("[Strings]\r\nName = \"Grüße\"\r\n")];

        Assert.Equal("Grüße", InfFile.Parse(bytes).Expand("%Name%"));
    }

    [Fact]
    public void Parse_Bytes_FallsBackToLatin1ForInvalidUtf8()
    {
        byte[] bytes = [.. Encoding.ASCII.GetBytes("[Strings]\nName = Caf"), 0xE9, (byte)'\n'];

        Assert.Equal("Café", InfFile.Parse(bytes).Expand("%Name%"));
    }

    [Fact]
    public void Parse_Bytes_RejectsOversizedInput()
    {
        var bytes = new byte[InfFile.MaxFileBytes + 1];

        Assert.Throws<InfFormatException>(() => InfFile.Parse(bytes));
    }
}
