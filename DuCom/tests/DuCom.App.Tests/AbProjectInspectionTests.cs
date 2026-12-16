using System.Globalization;
using System.Security;
using System.Text;
using System.Text.Json;
using DuCom.ViewModels;
using Xunit;

namespace DuCom.App.Tests;

public sealed class AbProjectInspectionTests
{
    [Theory]
    [InlineData("bin/NUL.bin")]
    [InlineData("aux.txt/out.bin")]
    [InlineData("bin/COM5 .bin")]
    [InlineData("LPT².log")]
    [InlineData("bin/CONOUT$")]
    public void DeviceNamesCannotBeBuildOutputs(string output)
    {
        var result = AbProjectInspection.Inspect(Project(targets: [Target("Debug", output: output)]), "Debug");
        Assert.False(result.Succeeded);
        Assert.Equal(AbInspectionCodes.OutputPathUnsafe, result.Code);
    }

    [Fact]
    public void SingleTargetProjectReturnsStructuredMetadata()
    {
        string xml = Project(targets: [Target("Debug", output: @"bin\Debug\app.bin", compiler: "riscv32-v3")]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.True(result.Succeeded);
        Assert.Equal("OK", result.Code);
        Assert.Equal("app", result.ProjectName);
        Assert.Equal("Debug", result.TargetName);
        Assert.Equal(AbTargetKind.Debug, result.TargetKind);
        Assert.Equal("riscv32-v3", result.ProjectCompilerId);
        Assert.Equal("riscv32-v3", result.TargetCompilerId);
        Assert.Equal("bin/Debug/app.bin", result.OutputRelativePath);
        Assert.Equal(1, result.TargetCount);
        Assert.Equal(Encoding.UTF8.GetByteCount(xml), result.InputUtf8Bytes);
        Assert.True(result.RequiresManualReview);
        Assert.True(result.StaticAnalysisOnly);
        Assert.Equal(AbProjectFindings.NoBuildHooks, result.Findings);
    }

    [Fact]
    public void MultiTargetProjectUsesOnlyTheExplicitlyRequestedTarget()
    {
        string xml = Project(targets:
        [
            Target("Debug", output: "bin/Debug/app.bin"),
            Target("Release", output: "bin/Release/app.bin"),
        ]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Release");

        Assert.True(result.Succeeded);
        Assert.Equal("Release", result.TargetName);
        Assert.Equal(AbTargetKind.Release, result.TargetKind);
        Assert.Equal("bin/Release/app.bin", result.OutputRelativePath);
        Assert.Equal(2, result.TargetCount);
    }

    [Fact]
    public void RequestedTargetMissingDoesNotFallBackToDebug()
    {
        string xml = Project(targets:
        [
            Target("Debug", output: "bin/Debug/app.bin"),
            Target("Release", output: "bin/Release/app.bin"),
        ]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Custom");

        Assert.False(result.Succeeded);
        Assert.Equal("TARGET_NOT_FOUND", result.Code);
        Assert.Null(result.TargetName);
        Assert.Null(result.OutputRelativePath);
        Assert.Equal(2, result.TargetCount);
    }

    [Fact]
    public void TargetSelectionIsCaseSensitive()
    {
        string xml = Project(targets: [Target("Debug")]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "debug");

        Assert.False(result.Succeeded);
        Assert.Equal("TARGET_NOT_FOUND", result.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" Debug")]
    [InlineData("Debug ")]
    [InlineData("..\\Debug")]
    public void MissingOrUnsafeRequestedTargetIsInvalid(string? target)
    {
        AbProjectInspectionResult result = AbProjectInspection.Inspect(Project(), target);

        Assert.False(result.Succeeded);
        Assert.Equal("INVALID_ARGUMENT", result.Code);
    }

    [Fact]
    public void DuplicateTargetIsRejected()
    {
        string xml = Project(targets: [Target("Debug"), Target("Debug", output: "bin/other.bin")]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("TARGET_DUPLICATE", result.Code);
    }

    [Fact]
    public void CaseInsensitiveDuplicateTargetIsRejected()
    {
        string xml = Project(targets: [Target("Debug"), Target("debug", output: "bin/other.bin")]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("TARGET_DUPLICATE", result.Code);
    }

    [Fact]
    public void BlankTargetTitleIsRejected()
    {
        string xml = Project(targets: [Target("")]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("TARGET_BLANK", result.Code);
    }

    [Fact]
    public void MissingTargetTitleIsRejected()
    {
        string xml = Project(targets: ["<Target><Option output=\"bin/app.bin\" /></Target>"]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("TARGET_BLANK", result.Code);
    }

    [Fact]
    public void InvalidTargetNameIsRejected()
    {
        string xml = Project(targets: [Target("..\\Debug"), Target("Debug")]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("TARGET_NAME_INVALID", result.Code);
    }

    [Fact]
    public void UnknownRootIsRejected()
    {
        AbProjectInspectionResult result = AbProjectInspection.Inspect("<Project />", "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("UNSUPPORTED_ROOT", result.Code);
    }

    [Fact]
    public void NamespacedRootIsRejected()
    {
        const string xml =
            "<cb:CodeBlocks_project_file xmlns:cb=\"urn:synthetic\"><cb:Project /></cb:CodeBlocks_project_file>";

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("UNSUPPORTED_ROOT", result.Code);
    }

    [Fact]
    public void MalformedXmlIsRejected()
    {
        AbProjectInspectionResult result = AbProjectInspection.Inspect(
            "<CodeBlocks_project_file><Project></CodeBlocks_project_file>",
            "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("XML_INVALID", result.Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyXmlIsRejected(string xml)
    {
        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("XML_EMPTY", result.Code);
    }

    [Fact]
    public void NullXmlIsInvalidArgument()
    {
        AbProjectInspectionResult result = AbProjectInspection.Inspect(null, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("INVALID_ARGUMENT", result.Code);
    }

    [Fact]
    public void OversizedInputIsRejected()
    {
        string xml = Project();
        int padding = AbProjectInspection.MaxInputBytes - Encoding.UTF8.GetByteCount(xml) + 1;
        string oversized = xml + new string(' ', padding);
        Assert.Equal(AbProjectInspection.MaxInputBytes + 1, Encoding.UTF8.GetByteCount(oversized));

        AbProjectInspectionResult result = AbProjectInspection.Inspect(oversized, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("INPUT_TOO_LARGE", result.Code);
    }

    [Fact]
    public void MaximumInputSizeIsAccepted()
    {
        string xml = Project();
        int padding = AbProjectInspection.MaxInputBytes - Encoding.UTF8.GetByteCount(xml);
        Assert.True(padding > 0);
        string exact = xml + new string(' ', padding);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(exact, "Debug");

        Assert.True(result.Succeeded);
        Assert.Equal(AbProjectInspection.MaxInputBytes, result.InputUtf8Bytes);
    }

    [Fact]
    public void MaximumInputSizeWithChineseCharactersIsAccepted()
    {
        string xml = Project(projectTitle: "研发工程", targets: [Target("调试目标")]);
        int padding = AbProjectInspection.MaxInputBytes - Encoding.UTF8.GetByteCount(xml);
        Assert.True(padding > 0);
        string exact = xml + new string(' ', padding);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(exact, "调试目标");

        Assert.True(result.Succeeded);
        Assert.Equal(AbProjectInspection.MaxInputBytes, result.InputUtf8Bytes);
        Assert.Equal("研发工程", result.ProjectName);
    }

    [Fact]
    public void DtdIsRejected()
    {
        const string xml =
            "<?xml version=\"1.0\"?><!DOCTYPE CodeBlocks_project_file><CodeBlocks_project_file />";

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("XML_UNSAFE", result.Code);
    }

    [Fact]
    public void ExternalEntityIsRejectedWithoutResolution()
    {
        const string xml =
            "<?xml version=\"1.0\"?><!DOCTYPE CodeBlocks_project_file ["
            + "<!ENTITY xxe SYSTEM \"file:///C:/secret.txt\">]>"
            + "<CodeBlocks_project_file>&xxe;</CodeBlocks_project_file>";

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("XML_UNSAFE", result.Code);
    }

    [Fact]
    public void ChineseProjectAndTargetNamesArePreserved()
    {
        string xml = Project(
            projectTitle: "研发工程",
            targets: [Target("调试目标", output: "bin/调试/app.bin")]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "调试目标");

        Assert.True(result.Succeeded);
        Assert.Equal("研发工程", result.ProjectName);
        Assert.Equal("调试目标", result.TargetName);
        Assert.Equal(AbTargetKind.Custom, result.TargetKind);
        Assert.Equal("bin/调试/app.bin", result.OutputRelativePath);
    }

    [Fact]
    public void XmlEscapingIsDecoded()
    {
        string xml = Project(
            projectTitle: "研发 & 测试",
            targets: [Target("Debug & 验证")]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug & 验证");

        Assert.True(result.Succeeded);
        Assert.Equal("研发 & 测试", result.ProjectName);
        Assert.Equal("Debug & 验证", result.TargetName);
    }

    [Fact]
    public void RelativePathWithSpacesIsPreserved()
    {
        string xml = Project(targets: [Target("Debug", output: "bin/My App/app.bin")]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.True(result.Succeeded);
        Assert.Equal("bin/My App/app.bin", result.OutputRelativePath);
    }

    [Theory]
    [InlineData(@"bin\Release\app.bin", "bin/Release/app.bin")]
    [InlineData(@"bin\Release/App.bin", "bin/Release/App.bin")]
    [InlineData("bin/Release/app.bin", "bin/Release/app.bin")]
    public void PathSeparatorsAreNormalizedToForwardSlashes(string output, string expected)
    {
        string xml = Project(targets: [Target("Debug", output: output)]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.True(result.Succeeded);
        Assert.Equal(expected, result.OutputRelativePath);
    }

    [Theory]
    [InlineData(@"C:\firmware\app.bin")]
    [InlineData("/opt/firmware/app.bin")]
    [InlineData(@"\\server\share\app.bin")]
    [InlineData("//server/share/app.bin")]
    [InlineData(@"..\..\app.bin")]
    [InlineData(@"bin\..\app.bin")]
    [InlineData(@"bin\.\app.bin")]
    [InlineData(@"bin\\app.bin")]
    [InlineData("bin/app.bin/")]
    [InlineData(@"C:app.bin")]
    [InlineData("bin./app.bin")]
    [InlineData("bin /app.bin")]
    [InlineData("bin/app?.bin")]
    [InlineData("bin/app|.bin")]
    [InlineData("")]
    public void UnsafeOutputPathIsRejected(string output)
    {
        string xml = Project(targets: [Target("Debug", output: output)]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("OUTPUT_PATH_UNSAFE", result.Code);
        Assert.Null(result.OutputRelativePath);
    }

    [Theory]
    [InlineData("%SDK_ROOT%\\app.bin")]
    [InlineData("$(CUSTOM_DIR)/app.bin")]
    [InlineData("$(TARGET_OUTPUT_DIR)app.bin")]
    [InlineData("$CUSTOM_DIR/app.bin")]
    public void MacroOutputPathIsUnresolved(string output)
    {
        string xml = Project(targets: [Target("Debug", output: output)]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("OUTPUT_PATH_UNRESOLVED", result.Code);
        Assert.Null(result.OutputRelativePath);
    }

    [Fact]
    public void MissingOutputDeclarationIsReported()
    {
        string xml = Project(targets: [Target("Debug", output: null)]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.True(result.Succeeded);
        Assert.Null(result.OutputRelativePath);
        Assert.True((result.Findings & AbProjectFindings.OutputNotDeclared) != 0);
    }

    [Fact]
    public void MultipleOutputDeclarationsAreAmbiguous()
    {
        string target =
            "<Target title=\"Debug\">"
            + "<Option output=\"bin/a.bin\" />"
            + "<Option output=\"bin/b.bin\" />"
            + "</Target>";
        string xml = Project(targets: [target]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("OUTPUT_PATH_AMBIGUOUS", result.Code);
    }

    [Fact]
    public void ProjectPreBuildHookIsReportedWithoutScriptText()
    {
        string xml = Project(projectExtra: ExtraCommands(before: "echo secret-marker"));

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.True(result.Succeeded);
        Assert.Equal(1, result.ProjectHooks.BeforeCount);
        Assert.True((result.Findings & AbProjectFindings.ProjectPreBuildHook) != 0);
        Assert.True(result.RequiresManualReview);
        Assert.DoesNotContain(
            "secret-marker",
            JsonSerializer.Serialize(result, JsonSerializerOptions.Web),
            StringComparison.Ordinal);
    }

    [Fact]
    public void ProjectPostBuildHookIsReported()
    {
        string xml = Project(projectExtra: ExtraCommands(after: "echo done"));

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.True(result.Succeeded);
        Assert.Equal(1, result.ProjectHooks.AfterCount);
        Assert.True((result.Findings & AbProjectFindings.ProjectPostBuildHook) != 0);
    }

    [Fact]
    public void BuildLevelProjectHookIsSupported()
    {
        string xml = Project(buildExtra: ExtraCommands(before: "echo build-level"));

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.True(result.Succeeded);
        Assert.Equal(1, result.ProjectHooks.BeforeCount);
        Assert.True((result.Findings & AbProjectFindings.ProjectPreBuildHook) != 0);
    }

    [Fact]
    public void TargetPreAndPostBuildHooksAreReported()
    {
        string xml = Project(targets: [Target("Debug", before: "echo before", after: "echo after")]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.True(result.Succeeded);
        Assert.Equal(1, result.TargetHooks.BeforeCount);
        Assert.Equal(1, result.TargetHooks.AfterCount);
        Assert.True((result.Findings & AbProjectFindings.TargetPreBuildHook) != 0);
        Assert.True((result.Findings & AbProjectFindings.TargetPostBuildHook) != 0);
    }

    [Fact]
    public void BothProjectAndTargetHooksAreReported()
    {
        string xml = Project(
            projectExtra: ExtraCommands(before: "echo project-before", after: "echo project-after"),
            targets: [Target("Debug", before: "echo target-before", after: "echo target-after")]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.True(result.Succeeded);
        Assert.True((result.Findings & AbProjectFindings.ProjectPreBuildHook) != 0);
        Assert.True((result.Findings & AbProjectFindings.ProjectPostBuildHook) != 0);
        Assert.True((result.Findings & AbProjectFindings.TargetPreBuildHook) != 0);
        Assert.True((result.Findings & AbProjectFindings.TargetPostBuildHook) != 0);
        Assert.True(result.RequiresManualReview);
    }

    [Fact]
    public void PlainHookAlsoCarriesUnknownBehaviorFinding()
    {
        string xml = Project(projectExtra: ExtraCommands(before: "echo hello"));

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.True(result.Succeeded);
        Assert.True((result.Findings & AbProjectFindings.ProjectPreBuildHook) != 0);
        Assert.True((result.Findings & AbProjectFindings.UnknownHookBehavior) != 0);
        Assert.True((result.Findings & AbProjectFindings.NoBuildHooks) == 0);
    }

    [Fact]
    public void HookModeWithoutTextIsAccepted()
    {
        string xml = Project(targets:
        [
            Target(
                "Debug",
                extraChildren:
                    "<ExtraCommands><Add before=\"echo before\" /><Mode after=\"always\" /></ExtraCommands>"),
        ]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.True(result.Succeeded);
        Assert.Equal(1, result.TargetHooks.BeforeCount);
        Assert.True((result.Findings & AbProjectFindings.TargetPreBuildHook) != 0);
    }

    [Fact]
    public void UnitAndExtensionsElementsAreAccepted()
    {
        string xml = Project(
            projectChildren: "<Unit filename=\"main.c\" /><Extensions><Plugin /></Extensions>");

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.True(result.Succeeded);
        Assert.Equal("app", result.ProjectName);
    }

    [Fact]
    public void IndirectScriptReferenceIsFlagged()
    {
        string xml = Project(targets: [Target("Debug", before: @"call tools\postbuild.bat")]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.True(result.Succeeded);
        Assert.True(result.TargetHooks.HasScriptReference);
        Assert.True((result.Findings & AbProjectFindings.IndirectScriptReference) != 0);
        Assert.DoesNotContain(
            "postbuild.bat",
            JsonSerializer.Serialize(result, JsonSerializerOptions.Web),
            StringComparison.Ordinal);
    }

    [Fact]
    public void PotentialDownloadReferenceIsFlagged()
    {
        string xml = Project(targets: [Target("Debug", after: "xmaker -b download.xm")]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.True(result.Succeeded);
        Assert.True(result.TargetHooks.HasPotentialDownloadReference);
        Assert.True((result.Findings & AbProjectFindings.PotentialDownloadReference) != 0);
    }

    [Fact]
    public void UnknownMacroIsFlagged()
    {
        string xml = Project(targets: [Target("Debug", before: "$(UNKNOWN_TOOL) -b app.dcf")]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.True(result.Succeeded);
        Assert.True(result.TargetHooks.HasUnknownMacro);
        Assert.True((result.Findings & AbProjectFindings.UnknownMacro) != 0);
        Assert.True((result.Findings & AbProjectFindings.PotentialDownloadReference) != 0);
    }

    [Fact]
    public void UnknownEnvironmentVariableInHookIsFlagged()
    {
        string xml = Project(targets: [Target("Debug", before: @"call %SDK_ROOT%\postbuild.bat")]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.True(result.Succeeded);
        Assert.True(result.TargetHooks.HasUnknownMacro);
        Assert.True(result.TargetHooks.HasScriptReference);
        Assert.True((result.Findings & AbProjectFindings.UnknownMacro) != 0);
        Assert.True((result.Findings & AbProjectFindings.IndirectScriptReference) != 0);
    }

    [Fact]
    public void KnownMacroIsNotFlaggedAsUnknown()
    {
        string xml = Project(targets: [Target("Debug", before: "$(TARGET_NAME).bin")]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.True(result.Succeeded);
        Assert.False(result.TargetHooks.HasUnknownMacro);
        Assert.True((result.Findings & AbProjectFindings.UnknownMacro) == 0);
        Assert.True((result.Findings & AbProjectFindings.TargetPreBuildHook) != 0);
    }

    [Fact]
    public void NoHooksFindingIsExplicit()
    {
        string xml = Project();

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.True(result.Succeeded);
        Assert.Equal(AbProjectFindings.NoBuildHooks, result.Findings);
        Assert.False(result.ProjectHooks.HasHooks);
        Assert.False(result.TargetHooks.HasHooks);
    }

    [Fact]
    public void UnknownHookChildIsRejected()
    {
        string xml = Project(targets: [Target("Debug", extraChildren: "<Unknown />")]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("UNSUPPORTED_STRUCTURE", result.Code);
    }

    [Fact]
    public void MultipleExtraCommandsAtTargetAreRejected()
    {
        string xml = Project(targets:
        [
            Target("Debug", extraChildren: ExtraCommands(before: "echo one") + ExtraCommands(after: "echo two")),
        ]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("UNSUPPORTED_STRUCTURE", result.Code);
    }

    [Fact]
    public void HookWithBothBeforeAndAfterIsRejected()
    {
        string xml = Project(targets:
        [
            Target("Debug", extraChildren: "<ExtraCommands><Add before=\"a\" after=\"b\" /></ExtraCommands>"),
        ]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("UNSUPPORTED_STRUCTURE", result.Code);
    }

    [Fact]
    public void HookWithNeitherBeforeNorAfterIsRejected()
    {
        string xml = Project(targets:
        [
            Target("Debug", extraChildren: "<ExtraCommands><Add /></ExtraCommands>"),
        ]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("UNSUPPORTED_STRUCTURE", result.Code);
    }

    [Fact]
    public void HookWithUnknownAttributeIsRejected()
    {
        string xml = Project(targets:
        [
            Target("Debug", extraChildren: "<ExtraCommands><Add before=\"echo\" extra=\"value\" /></ExtraCommands>"),
        ]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("UNSUPPORTED_STRUCTURE", result.Code);
    }

    [Fact]
    public void HookModeWithTextContentIsRejected()
    {
        string xml = Project(targets:
        [
            Target("Debug", extraChildren: "<ExtraCommands><Mode after=\"always\">evil</Mode></ExtraCommands>"),
        ]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("UNSUPPORTED_STRUCTURE", result.Code);
    }

    [Fact]
    public void TargetWithUnknownAttributeIsRejected()
    {
        string xml = Project(targets:
        [
            "<Target title=\"Debug\" extra=\"value\"><Option output=\"bin/app.bin\" /></Target>",
        ]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("UNSUPPORTED_STRUCTURE", result.Code);
    }

    [Fact]
    public void RootWithAttributeIsRejected()
    {
        string xml = Project().Replace(
            "<CodeBlocks_project_file>",
            "<CodeBlocks_project_file version=\"1\">",
            StringComparison.Ordinal);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("UNSUPPORTED_ROOT", result.Code);
    }

    [Fact]
    public void WhitespaceHookIsRejected()
    {
        string xml = Project(targets: [Target("Debug", before: "   ")]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("UNSUPPORTED_STRUCTURE", result.Code);
    }

    [Fact]
    public void UnknownProjectChildIsRejected()
    {
        string xml = Project(projectChildren: "<Environment />");

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("UNSUPPORTED_STRUCTURE", result.Code);
    }

    [Fact]
    public void UnknownBuildChildIsRejected()
    {
        string xml = Project(buildChildren: "<Unknown />");

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("UNSUPPORTED_STRUCTURE", result.Code);
    }

    [Fact]
    public void UnknownTargetChildIsRejected()
    {
        string xml = Project(targets: [Target("Debug", extraChildren: "<Unknown />")]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("UNSUPPORTED_STRUCTURE", result.Code);
    }

    [Fact]
    public void MisplacedExtraCommandsIsRejected()
    {
        string xml =
            "<CodeBlocks_project_file><FileVersion /><Project>"
            + "<Option title=\"app\" />"
            + "<Compiler><ExtraCommands><Add before=\"echo hidden\" /></ExtraCommands></Compiler>"
            + "<Build><Target title=\"Debug\"><Option output=\"bin/app.bin\" /></Target></Build>"
            + "</Project></CodeBlocks_project_file>";

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("UNSUPPORTED_STRUCTURE", result.Code);
    }

    [Fact]
    public void MisplacedHookShapedAddIsRejected()
    {
        string xml = Project(
            projectChildren: "<Compiler><Add before=\"echo hidden\" /></Compiler>");

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("UNSUPPORTED_STRUCTURE", result.Code);
    }

    [Fact]
    public void ProjectAndBuildExtraCommandsAreRejected()
    {
        string xml = Project(
            projectExtra: ExtraCommands(before: "echo project"),
            buildExtra: ExtraCommands(after: "echo build"));

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("UNSUPPORTED_STRUCTURE", result.Code);
    }

    [Fact]
    public void MissingProjectIsRejected()
    {
        AbProjectInspectionResult result = AbProjectInspection.Inspect(
            "<CodeBlocks_project_file><FileVersion /></CodeBlocks_project_file>",
            "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("PROJECT_MISSING", result.Code);
    }

    [Fact]
    public void MultipleProjectsAreRejected()
    {
        string xml =
            "<CodeBlocks_project_file>"
            + "<Project><Option title=\"one\" /><Build><Target title=\"Debug\" /></Build></Project>"
            + "<Project><Option title=\"two\" /><Build><Target title=\"Debug\" /></Build></Project>"
            + "</CodeBlocks_project_file>";

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("UNSUPPORTED_STRUCTURE", result.Code);
    }

    [Fact]
    public void MissingBuildIsRejected()
    {
        AbProjectInspectionResult result = AbProjectInspection.Inspect(
            "<CodeBlocks_project_file><Project><Option title=\"app\" /></Project></CodeBlocks_project_file>",
            "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("BUILD_MISSING", result.Code);
    }

    [Fact]
    public void MultipleBuildsAreRejected()
    {
        string xml =
            "<CodeBlocks_project_file><Project><Option title=\"app\" />"
            + "<Build /><Build />"
            + "</Project></CodeBlocks_project_file>";

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("UNSUPPORTED_STRUCTURE", result.Code);
    }

    [Fact]
    public void NoTargetsIsRejected()
    {
        string xml = Project(targets: []);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("TARGETS_MISSING", result.Code);
    }

    [Fact]
    public void MissingProjectTitleIsRejected()
    {
        string xml =
            "<CodeBlocks_project_file><Project><Option compiler=\"gcc\" />"
            + "<Build><Target title=\"Debug\" /></Build>"
            + "</Project></CodeBlocks_project_file>";

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("PROJECT_NAME_MISSING", result.Code);
    }

    [Fact]
    public void InvalidProjectTitleIsRejected()
    {
        AbProjectInspectionResult result = AbProjectInspection.Inspect(
            Project(projectTitle: "..\\app"),
            "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("PROJECT_NAME_INVALID", result.Code);
    }

    [Fact]
    public void ConflictingProjectTitlesAreRejected()
    {
        string xml =
            "<CodeBlocks_project_file><Project>"
            + "<Option title=\"one\" /><Option title=\"two\" />"
            + "<Build><Target title=\"Debug\" /></Build>"
            + "</Project></CodeBlocks_project_file>";

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("PROJECT_NAME_INVALID", result.Code);
    }

    [Fact]
    public void UnsafeCompilerIdIsRejected()
    {
        string xml = Project(projectCompiler: @"C:\tool\cc.exe");

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("UNSUPPORTED_STRUCTURE", result.Code);
    }

    [Fact]
    public void BuildLevelCompilerIsUsedAsFallback()
    {
        string xml = Project(projectCompiler: null, buildCompiler: "gcc", targets: [Target("Debug", compiler: null)]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.True(result.Succeeded);
        Assert.Equal("gcc", result.ProjectCompilerId);
        Assert.Null(result.TargetCompilerId);
    }

    [Fact]
    public void ProjectAndBuildCompilerConflictIsRejected()
    {
        string xml = Project(projectCompiler: "gcc", buildCompiler: "clang");

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.False(result.Succeeded);
        Assert.Equal("UNSUPPORTED_STRUCTURE", result.Code);
    }

    [Fact]
    public void CompilerIdsAreReportedSeparately()
    {
        string xml = Project(projectCompiler: "gcc", targets: [Target("Debug", compiler: "riscv32-v3")]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.True(result.Succeeded);
        Assert.Equal("gcc", result.ProjectCompilerId);
        Assert.Equal("riscv32-v3", result.TargetCompilerId);
    }

    [Fact]
    public void SixtyFourTargetsAreAccepted()
    {
        string[] targets = [.. Enumerable.Range(1, 64).Select(index => Target($"Target{index}"))];
        string xml = Project(targets: targets);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Target64");

        Assert.True(result.Succeeded);
        Assert.Equal(64, result.TargetCount);
        Assert.Equal("Target64", result.TargetName);
    }

    [Fact]
    public void SixtyFiveTargetsAreRejected()
    {
        string[] targets = [.. Enumerable.Range(1, 65).Select(index => Target($"Target{index}"))];
        string xml = Project(targets: targets);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Target1");

        Assert.False(result.Succeeded);
        Assert.Equal("TARGET_LIMIT_EXCEEDED", result.Code);
        Assert.Equal(65, result.TargetCount);
    }

    [Fact]
    public void CommentsAndProcessingInstructionsAreIgnored()
    {
        string xml =
            "<?xml version=\"1.0\"?>"
            + "<?xml-stylesheet type=\"text/xsl\" href=\"file:///C:/secret.xsl\"?>"
            + "<!-- synthetic comment -->"
            + Project();

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");

        Assert.True(result.Succeeded);
        Assert.Equal("app", result.ProjectName);
    }

    [Fact]
    public void HookTextAndSensitivePathsAreNotReturned()
    {
        string xml = Project(
            targets: [Target("Debug", before: @"/opt/secret/tool.sh --token SECRET-VALUE")]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");
        string serialized = JsonSerializer.Serialize(result, JsonSerializerOptions.Web);

        Assert.True(result.Succeeded);
        Assert.DoesNotContain("/opt/secret", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-VALUE", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain("tool.sh", serialized, StringComparison.Ordinal);
        Assert.True((result.Findings & AbProjectFindings.IndirectScriptReference) != 0);
    }

    [Fact]
    public void UnsafeOutputErrorCarriesNoPath()
    {
        string xml = Project(targets: [Target("Debug", output: @"C:\secret\app.bin")]);

        AbProjectInspectionResult result = AbProjectInspection.Inspect(xml, "Debug");
        string serialized = JsonSerializer.Serialize(result, JsonSerializerOptions.Web);

        Assert.False(result.Succeeded);
        Assert.Equal("OUTPUT_PATH_UNSAFE", result.Code);
        Assert.Null(result.OutputRelativePath);
        Assert.DoesNotContain(@"C:\secret", serialized, StringComparison.Ordinal);
    }

    private static string Project(
        string projectTitle = "app",
        string? projectCompiler = "riscv32-v3",
        string? buildCompiler = null,
        string? projectExtra = null,
        string? buildExtra = null,
        IEnumerable<string>? targets = null,
        string? projectChildren = null,
        string? buildChildren = null)
    {
        var xml = new StringBuilder();
        xml.Append("<CodeBlocks_project_file><FileVersion major=\"1\" minor=\"6\" /><Project>");
        xml.Append(CultureInfo.InvariantCulture, $"<Option title=\"{Escape(projectTitle)}\" />");
        if (projectCompiler is not null)
        {
            xml.Append(CultureInfo.InvariantCulture, $"<Option compiler=\"{Escape(projectCompiler)}\" />");
        }

        if (projectExtra is not null)
        {
            xml.Append(projectExtra);
        }

        if (projectChildren is not null)
        {
            xml.Append(projectChildren);
        }

        xml.Append("<Build>");
        if (buildCompiler is not null)
        {
            xml.Append(CultureInfo.InvariantCulture, $"<Option compiler=\"{Escape(buildCompiler)}\" />");
        }

        if (buildExtra is not null)
        {
            xml.Append(buildExtra);
        }

        foreach (string target in targets ?? [Target("Debug")])
        {
            xml.Append(target);
        }

        if (buildChildren is not null)
        {
            xml.Append(buildChildren);
        }

        xml.Append("</Build></Project></CodeBlocks_project_file>");
        return xml.ToString();
    }

    private static string Target(
        string title = "Debug",
        string? output = "bin/Debug/app.bin",
        string? compiler = "riscv32-v3",
        string? before = null,
        string? after = null,
        string? extraChildren = null)
    {
        var xml = new StringBuilder();
        xml.Append(CultureInfo.InvariantCulture, $"<Target title=\"{Escape(title)}\">");
        if (output is not null)
        {
            xml.Append(CultureInfo.InvariantCulture, $"<Option output=\"{Escape(output)}\" />");
        }

        if (compiler is not null)
        {
            xml.Append(CultureInfo.InvariantCulture, $"<Option compiler=\"{Escape(compiler)}\" />");
        }

        if (before is not null || after is not null)
        {
            xml.Append(ExtraCommands(before, after));
        }

        if (extraChildren is not null)
        {
            xml.Append(extraChildren);
        }

        xml.Append("</Target>");
        return xml.ToString();
    }

    private static string ExtraCommands(string? before = null, string? after = null)
    {
        var xml = new StringBuilder("<ExtraCommands>");
        if (before is not null)
        {
            xml.Append(CultureInfo.InvariantCulture, $"<Add before=\"{Escape(before)}\" />");
        }

        if (after is not null)
        {
            xml.Append(CultureInfo.InvariantCulture, $"<Add after=\"{Escape(after)}\" />");
        }

        xml.Append("</ExtraCommands>");
        return xml.ToString();
    }

    private static string Escape(string value) => SecurityElement.Escape(value) ?? value;
}
