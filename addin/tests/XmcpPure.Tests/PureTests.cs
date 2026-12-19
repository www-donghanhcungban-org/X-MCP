using System.Text.Json.Nodes;
using Xmcp;

namespace XmcpPure.Tests;

public class FingerprintTests
{
    private static JsonObject Obj(string json) => (JsonObject)JsonNode.Parse(json)!;

    [Fact]
    public void KeyOrderAndDryRunDoNotMatter()
    {
        var a = Pure.Fingerprint("c", Obj("""{"a":1,"b":[1,2],"dryRun":true}"""), "d");
        var b = Pure.Fingerprint("c", Obj("""{"dryRun":false,"b":[1,2],"a":1}"""), "d");
        Assert.Equal(a, b);
    }

    [Fact]
    public void DifferentMeaningGivesDifferentFingerprint()
    {
        var baseline = Pure.Fingerprint("c", Obj("""{"a":1,"b":[1,2]}"""), "d");
        Assert.NotEqual(baseline, Pure.Fingerprint("c", Obj("""{"a":1,"b":[2,1]}"""), "d")); // thứ tự mảng có nghĩa
        Assert.NotEqual(baseline, Pure.Fingerprint("c", Obj("""{"a":2,"b":[1,2]}"""), "d"));
        Assert.NotEqual(baseline, Pure.Fingerprint("x", Obj("""{"a":1,"b":[1,2]}"""), "d"));
        Assert.NotEqual(baseline, Pure.Fingerprint("c", Obj("""{"a":1,"b":[1,2]}"""), "e"));
        Assert.NotEqual(
            Pure.Fingerprint("c", Obj("""{"a":1}"""), "d"), Pure.Fingerprint("c", Obj("""{"a":1.0}"""), "d"));
    }

    [Fact]
    public void PlanDigestDependsOnContentAndOrder()
    {
        Assert.Equal(Pure.PlanDigest(["a", "b"]), Pure.PlanDigest(["a", "b"]));
        Assert.NotEqual(Pure.PlanDigest(["a", "b"]), Pure.PlanDigest(["b", "a"]));
        Assert.NotEqual(Pure.PlanDigest(["a"]), Pure.PlanDigest(["a", "locked:0"]));
    }
}

public class HandleTests
{
    [Theory]
    [InlineData("1A", "1A")]
    [InlineData("1a", "1A")]
    [InlineData("001A", "1A")]
    [InlineData(" 2a81 ", "2A81")]
    [InlineData("7FFFFFFFFFFFFFFF", "7FFFFFFFFFFFFFFF")]
    public void AcceptsAndNormalises(string input, string expected)
    {
        Assert.True(Pure.TryParseHandle(input, out _, out var canonical));
        Assert.Equal(expected, canonical);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("0")]
    [InlineData("0x1A")]
    [InlineData("-1")]
    [InlineData("FFFFFFFFFFFFFFFF")] // thành -1 nếu không chặn
    [InlineData("10000000000000000")] // 17 chữ số
    [InlineData("1G")]
    [InlineData("1 A")]
    public void Rejects(string? input) => Assert.False(Pure.TryParseHandle(input, out _, out _));
}

public class MTextTests
{
    [Fact]
    public void ReplacesOnlyInPlainSegments()
    {
        var result = Pure.ReplaceInMText(@"\A1;Tầng 1\PPhòng A", "1", "2", out var count);
        Assert.Equal(@"\A1;Tầng 2\PPhòng A", result); // \A1; giữ nguyên, chỉ "Tầng 1" → "Tầng 2"
        Assert.Equal(1, count);
    }

    [Fact]
    public void ControlLettersAreNotText()
    {
        var result = Pure.ReplaceInMText(@"A\PB", "P", "Q", out var count);
        Assert.Equal(@"A\PB", result); // \P là xuống dòng, không phải chữ P
        Assert.Equal(0, count);
    }

    [Fact]
    public void HeightAndFontCodesAreUntouched()
    {
        var result = Pure.ReplaceInMText(@"{\H2.5x;Cao 2.5m}", "2.5", "3", out var count);
        Assert.Equal(@"{\H2.5x;Cao 3m}", result);
        Assert.Equal(1, count);
    }

    [Fact]
    public void FindNeverSpansAcrossACode()
    {
        var result = Pure.ReplaceInMText(@"AB\PCD", @"B\PC", "X", out var count);
        Assert.Equal(@"AB\PCD", result);
        Assert.Equal(0, count);
    }

    [Fact]
    public void PlainTextBehavesLikeReplace()
    {
        Assert.Equal("Y Y", Pure.ReplaceInMText("x x", "x", "Y", out var n));
        Assert.Equal(2, n);
    }

    [Fact]
    public void UnterminatedCodeAndTrailingBackslashDoNotCrash()
    {
        Assert.Equal(@"ab\H2", Pure.ReplaceInMText(@"ab\H2", "2", "3", out var c1)); // mã chưa đóng: coi là mã
        Assert.Equal(0, c1);
        Assert.Equal(@"zz\", Pure.ReplaceInMText(@"aa\", "a", "z", out var c2));
        Assert.Equal(2, c2);
    }

    [Theory]
    [InlineData(@"a\b", true)]
    [InlineData("a{b", true)]
    [InlineData("a}b", true)]
    [InlineData("abc", false)]
    public void DetectsFormatChars(string text, bool expected) => Assert.Equal(expected, Pure.HasFormatChars(text));
}

public class ArgsTests
{
    private static JsonObject Obj(string json) => (JsonObject)JsonNode.Parse(json)!;

    [Fact]
    public void MissingKeyIsFine()
    {
        Assert.Null(Pure.GetInt(Obj("{}"), "n", out var v));
        Assert.Null(v);
    }

    [Theory]
    [InlineData("""{"n":10}""", 10)]
    [InlineData("""{"n":-3}""", -3)]
    public void ReadsIntegers(string json, int expected)
    {
        Assert.Null(Pure.GetInt(Obj(json), "n", out var v));
        Assert.Equal(expected, v);
    }

    [Theory]
    [InlineData("""{"n":10.5}""")]
    [InlineData("""{"n":"10"}""")]
    [InlineData("""{"n":true}""")]
    [InlineData("""{"n":[1]}""")]
    public void WrongTypeIsAnErrorNotADefault(string json) =>
        Assert.StartsWith("E-ARGS", Pure.GetInt(Obj(json), "n", out _));

    [Theory]
    [InlineData("""{"b":"true"}""")]
    [InlineData("""{"b":1}""")]
    public void BoolMustBeBool(string json) => Assert.StartsWith("E-ARGS", Pure.GetBool(Obj(json), "b", out _));

    [Fact]
    public void StringMustBeString()
    {
        Assert.StartsWith("E-ARGS", Pure.GetString(Obj("""{"s":5}"""), "s", out _));
        Assert.Null(Pure.GetString(Obj("""{"s":"x"}"""), "s", out var s));
        Assert.Equal("x", s);
    }

    [Fact]
    public void DoubleMustBeFiniteNumber()
    {
        Assert.Null(Pure.GetDouble(Obj("""{"x":1.5}"""), "x", out var x));
        Assert.Equal(1.5, x);
        Assert.Null(Pure.GetDouble(Obj("""{"x":-3}"""), "x", out var n)); // số nguyên cũng là số thực
        Assert.Equal(-3.0, n);
        Assert.Null(Pure.GetDouble(Obj("""{}"""), "x", out var none));
        Assert.Null(none);
        Assert.StartsWith("E-ARGS", Pure.GetDouble(Obj("""{"x":"1"}"""), "x", out _));
        Assert.StartsWith("E-ARGS", Pure.GetDouble(Obj("""{"x":true}"""), "x", out _));
        Assert.StartsWith("E-ARGS", Pure.GetDouble(Obj("""{"x":1e999}"""), "x", out _)); // tràn thành Infinity
    }

    [Theory]
    [InlineData("OG-ONG-W150")]
    [InlineData("OG-PK-CO90-W400")]
    [InlineData("NN-PK-NOI")]
    [InlineData("OD-ONG-D15.9")]
    public void AcceptsKhoBlockNames(string name) => Assert.True(Pure.IsKhoBlockName(name));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("OG-ONG")]
    [InlineData("XX-PK-NOI")]
    [InlineData("OG-PK-")]
    [InlineData("OG-PK--x")]
    [InlineData("../OG-PK-NOI")]
    [InlineData("OG-PK-NOI\\x")]
    [InlineData("OG-PK-NOI x")]
    [InlineData("og-pk-noi")]
    [InlineData("OG-PK-NOI\n")] // `$` của .NET khớp trước dấu xuống dòng cuối; phải dùng \z
    public void RejectsOtherNames(string? name) => Assert.False(Pure.IsKhoBlockName(name));

    [Fact]
    public void KhoBlockNameLengthIsBounded() =>
        Assert.False(Pure.IsKhoBlockName("OG-PK-" + new string('A', 80)));

    [Fact]
    public void DuplicateKeysAreRejectedAtParseTime()
    {
        Assert.Throws<System.Text.Json.JsonException>(() => Pure.ParseObject("""{"a":1,"a":2}"""));
        Assert.Throws<System.Text.Json.JsonException>(() => Pure.ParseObject("""{"x":{"a":1,"a":2}}"""));
        Assert.Equal(1, Pure.ParseObject("""{"a":1}""")!["a"]!.GetValue<int>());
        Assert.Null(Pure.ParseObject("[1]")); // không phải đối tượng
    }
}
