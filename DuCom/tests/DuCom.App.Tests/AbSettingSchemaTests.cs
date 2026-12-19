using DuCom.Services;
using System.IO;
using System.Text;
using Xunit;

namespace DuCom.App.Tests;

public sealed class AbSettingSchemaTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ducom-xcfg-");
    private string PathToSchema => Path.Combine(_root.FullName, "xcfg.xm");

    private IReadOnlyDictionary<string, AbSettingField> Parse(string text, Encoding? encoding = null)
    {
        File.WriteAllText(PathToSchema, text, encoding ?? Encoding.UTF8);
        return AbSettingSchema.Load(PathToSchema);
    }

    [Fact]
    public void LabelsAndValuesFollowVendorStorageAndTolerateKnownSeparators()
    {
        var fields = Parse("""
            config(SUB, "通话", "说明", SPEECH_EN);
            config(CHECK, "开关", "提示", ENABLE, 1 SPEECH_EN);
            config(LIST, "速率", "可选项, 不含序号", RATE, 3, "10mA",, "20mA", "30mA" 0, ENABLE);
            config(LISTVAL, "通道", "声道", CH, BIT, 4, 2, 2, ("左(默认),右", 2), ("右", 9) ENABLE);
            config(LISTVAL, "时长", "关闭时间", TIMEOUT, SHORT, 120, 2, ("立即", 0), ("2分钟", 120);
            """);
        Assert.Equal(4, fields.Count);
        Assert.Equal("ENABLE", fields["enable"].Key);
        Assert.Equal("SPEECH_EN", fields["enable"].DependsOn);
        Assert.True(fields["ENABLE"].Accepts("True"));
        Assert.True(fields["ENABLE"].Accepts("False"));
        Assert.False(fields["ENABLE"].Accepts("1"));
        Assert.Equal("通话", fields["CH"].Group);
        Assert.Equal("SPEECH_EN", fields["CH"].GroupDependsOn);
        Assert.Equal("ENABLE", fields["CH"].DependsOn);
        Assert.Equal("可选项, 不含序号", fields["rate"].Hint);
        Assert.True(fields["rate"].Accepts("10mA"));
        Assert.False(fields["rate"].Accepts("0"));
        Assert.Equal(new AbSettingOption("左(默认),右", "2"), fields["CH"].Options[0]);
        Assert.False(fields["CH"].Accepts("右"));
        Assert.False(fields["CH"].Accepts("3"));
        Assert.True(fields["CH"].Accepts("9"));
        Assert.True(fields["TIMEOUT"].Accepts("120"));
    }

    [Theory]
    [InlineData("-6",true)]
    [InlineData("-7",false)]
    [InlineData("32",true)]
    [InlineData("33",false)]
    [InlineData(" 1",false)]
    [InlineData("+3",false)]
    [InlineData("2.3",false)]
    [InlineData("00",false)]
    [InlineData("1\0",false)]
    [InlineData("9999999999999999999999999",false)]
    public void SignedNumbersRequireExactDecimalRepresentation(string value, bool valid)
    {
        var field = Parse("config(S8, \"增益\", \"\", GAIN, -6, 32, 0);")["gain"];
        Assert.Equal(-6, field.Min);
        Assert.Equal(32, field.Max);
        Assert.Equal(valid, field.Accepts(value));
    }

    [Fact]
    public void TextUsesUtf8BytesEvenForGbkSchemaAndRejectsInvalidXml()
    {
        var fields = Parse("config(TEXT, \"蓝牙名\", \"\", NAME, 6, \"Title\");", CodePagesEncodingProvider.Instance.GetEncoding(936)!);
        var field = fields["name"];
        Assert.Equal("蓝牙名", field.Label);
        Assert.Equal(6, field.MaxBytes);
        Assert.True(field.Accepts("蓝牙"));
        Assert.True(field.Accepts("ab🎵"));
        Assert.False(field.Accepts("蓝牙X"));
        Assert.False(field.Accepts("\uD800"));
        Assert.False(field.Accepts("A\nB"));
        Assert.False(field.Accepts(" "));
    }

    [Fact]
    public void RelationshipAndKeepStateAreScopedAndCommentsAreNotCommands()
    {
        var fields=Parse("""
            #config(CHECK, "ignored", "", SKIP1, 1);
            /*
            config(CHECK, "ignored", "", SKIP2, 1);
            */
            config(CHECK, "切换", "", MODE, 0);
            config(RELATE, MODE, 0);
            config(BIT, "电压", "", VOLT, 4, 0, 15, 0);
            config(RELATE);
            config(BYTE, "电平", "", LEVEL, 10, 120, 20);
            config( KEEP );
            config(BYTE, "产测校准", "", CAL, 0, 63, 0);
            config(KEEPEND)
            config(CHECK, "功能", "", FUNC, 0);
            makecfgfile(ignored);
            """);
        Assert.Equal(5, fields.Count);
        Assert.Equal("MODE", fields["volt"].DependsOn);
        Assert.False(fields["volt"].DependsOnValue);
        Assert.True(fields["volt"].Accepts("15"));
        Assert.False(fields["volt"].Accepts("16"));
        Assert.Null(fields["level"].DependsOn);
        Assert.True(fields["level"].Accepts("120"));
        Assert.False(fields["level"].Accepts("9"));
        Assert.False(fields["cal"].Accepts("0"));
        Assert.True(fields["func"].Accepts("False"));
    }

    [Fact]
    public void AmbiguousUnsupportedAndProtectedFieldsRemainReadOnly()
    {
        var fields=Parse("""
            config(BYTE, "a", "", A, 0, 100, 0);
            config(CHECK, "a", "", a, 0);
            config(BYTE, "b", "", B, 0, 256, 0);
            config(BIT, "c", "", C, 2, 0, 4, 0);
            config(CHECK, "d", "", D, 0); run(abc);
            config(LIST, "e", "", E, 2, "one", 0);
            config(LISTVAL, "f", "", F, BIT, 2, 0, 2, ("a", 0), ("b", 0));
            config(BUF, "g", "", G, 32);
            config(LED, "h", "", H, 0x02, 0x01, 10, 255);
            config(MAC, "i", "", I, 6);
            config(TEXT, "j", "", TEST_KEY, 6, "");
            """);
        Assert.Equal(18, fields.Count);
        Assert.Contains("H_REDPAT", fields.Keys);
        Assert.Contains("I_MODE", fields.Keys);
        Assert.All(fields.Values, field => { Assert.Equal("readonly", field.Kind); Assert.False(field.Accepts("0")); });
    }

    [Fact]
    public void MissingOrOversizeSchemaNeverEnablesEditing()
    {
        Assert.Empty(AbSettingSchema.Load(PathToSchema));
        Assert.Throws<InvalidDataException>(() => Parse(new string('x', 1024*1024 + 1)));
    }

    public void Dispose() => _root.Delete(true);
}
