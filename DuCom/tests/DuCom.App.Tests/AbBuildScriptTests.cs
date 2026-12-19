using System.IO;
using System.Text;
using DuCom.Services;
using Xunit;

namespace DuCom.App.Tests;

public sealed class AbBuildScriptTests : IDisposable
{
    private readonly DirectoryInfo _bin = Directory.CreateTempSubdirectory("ducom-build-hooks-");
    private string Pre => Path.Combine(_bin.FullName, "prebuild.bat");
    private string Post => Path.Combine(_bin.FullName, "postbuild.bat");
    private const string End = "exit /b 0\n:err\n@echo off\nif \"%1\"==\"\" pause\nexit /b 1";
    private const string Download = "riscv32-elf-xmaker -b download.xm || goto err";
    private const string Prebuild = """
        @echo off
        REM 资源打包
        cd /d %~dp0
        riscv32-elf-xmaker   -b res.xm || goto err
        riscv32-elf-xmaker -b res2.xm || goto err
        riscv32-elf-xmaker -b res_user.bat || goto err
        riscv32-elf-xmaker -b xcfg.xm || goto err
        """;
    private const string Postbuild = """
        cd /d %~dp0
        set proj_name=app
        cd ..\..\
        for %%a in ("%cd%") do (
            echo 1 > %cd%\Output\obj\projects\%%~nxa\ram.o
            echo 1 > %cd%\Output\obj\projects\%%~nxa\Output\bin\app.o
            echo 1 > %cd%\Output\obj\projects\%%~nxa\Output\bin\download.o
            echo 1 > %cd%\Output\obj\projects\%%~nxa\Output\bin\res.o
            echo 1 > %cd%\Output\obj\projects\%%~nxa\Output\bin\xcfg.o
        )
        cd Output\bin\
        riscv32-elf-objcopy -O binary %proj_name%.rv32 %proj_name%.bin || goto err
        riscv32-elf-xmaker -b appxm.o || goto err
        if exist C:\upload\upload.bat   (call C:\upload\upload.bat -D AB1234 %proj_name%.dcf)
        """;

    [Theory]
    [InlineData(true, "\r\n")]
    [InlineData(false, "\n")]
    public void RewritesOnlyBuildCommandsAndDropsOldSuccessMarker(bool generatedResource, string newline)
    {
        var marker = Path.Combine(_bin.FullName, AbBuildScripts.PreMarker);
        File.WriteAllText(marker, "ok");
        var pre = generatedResource ? Prebuild.Replace("res.xm", "res.bat", StringComparison.Ordinal)
            : Prebuild + "\nif exist \"res_user\" (\n  rd /s /q \"res_user\" || goto err\n)";
        var encoding = generatedResource ? CodePagesEncodingProvider.Instance.GetEncoding(936)! : Encoding.UTF8;
        File.WriteAllText(Pre, (pre + "\n" + End).ReplaceLineEndings(newline), encoding);
        File.WriteAllText(Post, (Postbuild + "\n" + Download + "\n" + End).ReplaceLineEndings(newline), encoding);
        AbBuildScripts.Prepare(_bin.FullName);
        Assert.False(File.Exists(marker));
        var before = File.ReadAllText(Pre);
        Assert.Contains(generatedResource ? "-b res.bat" : "-b res.xm", before, StringComparison.Ordinal);
        Assert.Contains(">.ducom-pre-ok echo ok || goto err\r\nexit /b 0", before, StringComparison.Ordinal);
        var after = File.ReadAllText(Post);
        Assert.Contains("-b appxm.o || goto err", after, StringComparison.Ordinal);
        Assert.Contains("echo 1 > \"%cd%\\Output", after, StringComparison.Ordinal);
        Assert.DoesNotContain("download.xm", after, StringComparison.Ordinal);
        Assert.DoesNotContain("upload.bat", after, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("res.xm", "download.xm")]
    [InlineData("xcfg.xm", "xcfg.xm & call other.cmd")]
    [InlineData("%proj_name%.dcf", "%proj_name%.dcf) & (call custom.cmd")]
    [InlineData("AB1234", "AB1234 & custom")]
    [InlineData("appxm.o", "appxm.o\nexit /b 0")]
    [InlineData("appxm.o", "appxm.o\npowershell.exe -File anything.ps1")]
    [InlineData("download.xm", "other.xm")]
    [InlineData(Download, Download + "\n" + Download)]
    public void RejectsUnreviewedCommandsBeforeRewritingEitherFile(string token, string replacement)
    {
        var pre = (Prebuild + "\n" + End).Replace(token, replacement, StringComparison.Ordinal);
        var post = (Postbuild + "\n" + Download + "\n" + End).Replace(token, replacement, StringComparison.Ordinal);
        File.WriteAllText(Pre, pre);
        File.WriteAllText(Post, post);
        var error = Assert.Throws<InvalidDataException>(() => AbBuildScripts.Prepare(_bin.FullName));
        Assert.Equal("HOOK_CHANGED", error.Message);
        Assert.Equal(pre, File.ReadAllText(Pre));
        Assert.Equal(post, File.ReadAllText(Post));
    }

    public void Dispose() => _bin.Delete(true);
}
