using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace DuCom.ViewModels;

/// <summary>
/// Stable result codes for the offline Code::Blocks project inspection. The set is intentionally
/// small: a caller learns which structural gate refused the document, never the script body, a
/// resolved absolute path or an exception message.
/// </summary>
internal static class AbInspectionCodes
{
    internal const string Ok = "OK";
    internal const string InvalidArgument = "INVALID_ARGUMENT";
    internal const string InputTooLarge = "INPUT_TOO_LARGE";
    internal const string XmlEmpty = "XML_EMPTY";
    internal const string XmlInvalid = "XML_INVALID";
    internal const string XmlUnsafe = "XML_UNSAFE";
    internal const string UnsupportedRoot = "UNSUPPORTED_ROOT";
    internal const string UnsupportedStructure = "UNSUPPORTED_STRUCTURE";
    internal const string ProjectMissing = "PROJECT_MISSING";
    internal const string ProjectNameMissing = "PROJECT_NAME_MISSING";
    internal const string ProjectNameInvalid = "PROJECT_NAME_INVALID";
    internal const string BuildMissing = "BUILD_MISSING";
    internal const string TargetsMissing = "TARGETS_MISSING";
    internal const string TargetLimitExceeded = "TARGET_LIMIT_EXCEEDED";
    internal const string TargetBlank = "TARGET_BLANK";
    internal const string TargetNameInvalid = "TARGET_NAME_INVALID";
    internal const string TargetDuplicate = "TARGET_DUPLICATE";
    internal const string TargetNotFound = "TARGET_NOT_FOUND";
    internal const string OutputPathAmbiguous = "OUTPUT_PATH_AMBIGUOUS";
    internal const string OutputPathUnsafe = "OUTPUT_PATH_UNSAFE";
    internal const string OutputPathUnresolved = "OUTPUT_PATH_UNRESOLVED";
}

/// <summary>
/// Findings are observations, not a safety verdict. A clean finding set still requires manual
/// review: static XML inspection cannot prove how Code::Blocks, a compiler driver or a vendor
/// downloader behaves at execution time.
/// </summary>
[Flags]
internal enum AbProjectFindings
{
    None = 0,
    NoBuildHooks = 1 << 0,
    ProjectPreBuildHook = 1 << 1,
    ProjectPostBuildHook = 1 << 2,
    TargetPreBuildHook = 1 << 3,
    TargetPostBuildHook = 1 << 4,
    IndirectScriptReference = 1 << 5,
    PotentialDownloadReference = 1 << 6,
    UnknownMacro = 1 << 7,
    OutputNotDeclared = 1 << 8,
    UnknownHookBehavior = 1 << 9,
}

/// <summary>Whether the selected target is conventionally named Debug, Release or something else.</summary>
internal enum AbTargetKind
{
    Debug,
    Release,
    Custom,
}

/// <summary>
/// Summarised hook evidence. The hook text itself is never retained in the result: only counts and
/// heuristic signals are exposed. Signals are deliberately conservative and do not assert that a
/// download will happen.
/// </summary>
internal sealed record AbHookProfile(
    int BeforeCount,
    int AfterCount,
    bool HasUnknownMacro,
    bool HasScriptReference,
    bool HasPotentialDownloadReference)
{
    internal static AbHookProfile Empty { get; } = new(0, 0, false, false, false);

    internal bool HasHooks => BeforeCount > 0 || AfterCount > 0;
}

/// <summary>
/// Result of the offline project inspection. It is metadata only: no command line, no resolved
/// absolute path, no script body and no claim that the project is safe to build or download.
/// </summary>
internal sealed record AbProjectInspectionResult(
    string Code,
    bool Succeeded,
    string? ProjectName,
    string? TargetName,
    AbTargetKind? TargetKind,
    string? ProjectCompilerId,
    string? TargetCompilerId,
    string? OutputRelativePath,
    AbHookProfile ProjectHooks,
    AbHookProfile TargetHooks,
    AbProjectFindings Findings,
    int TargetCount,
    int? InputUtf8Bytes,
    bool RequiresManualReview,
    bool StaticAnalysisOnly);

/// <summary>
/// Pure in-memory inspection of a Code::Blocks .cbp document. The caller supplies the XML text and
/// the exact target name; this type never reads a file, resolves a path, starts a process, executes a
/// hook or generates a command line. DTD and external resources are refused before parsing.
/// </summary>
internal static class AbProjectInspection
{
    internal const int MaxInputBytes = 256 * 1024;
    internal const int MaxTargets = 64;
    internal const int MaxNameLength = 128;
    internal const int MaxOutputPathLength = 512;
    internal const int MaxPathSegmentLength = 255;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly Regex CompilerIdPattern = new(
        "^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$",
        RegexOptions.CultureInvariant);

    // No fixed upper bound on the captured name: an over-long name is itself unknown and must be
    // reported instead of silently escaping the allow-list check.
    private static readonly Regex CodeBlocksMacroPattern = new(
        @"\$\((?<name>[^)]*)\)",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static readonly Regex WindowsVariablePattern = new(
        @"%(?<name>[A-Za-z_][A-Za-z0-9_]*)%",
        RegexOptions.CultureInvariant);

    // Deliberately does not match the "(" of "$(NAME)"; that form is handled above.
    private static readonly Regex ShellVariablePattern = new(
        @"(?<!\$)\$(?<name>[A-Za-z_][A-Za-z0-9_]*)",
        RegexOptions.CultureInvariant);

    private static readonly HashSet<string> KnownMacros = new(StringComparer.Ordinal)
    {
        "TARGET_NAME",
        "TARGET_OUTPUT_DIR",
        "TARGET_OUTPUT_BASENAME",
        "TARGET_OUTPUT_FILE",
        "PROJECT_NAME",
        "PROJECT_DIR",
        "PROJECT_FILENAME",
        "WORKSPACE_NAME",
        "WORKSPACE_DIR",
        "WORKSPACE_FILENAME",
        "CODEBLOCKS",
    };

    private static readonly HashSet<string> ScriptInterpreters = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd",
        "cmd.exe",
        "powershell",
        "powershell.exe",
        "pwsh",
        "pwsh.exe",
        "bash",
        "bash.exe",
        "sh",
        "sh.exe",
        "python",
        "python.exe",
        "python3",
        "python3.exe",
        "wscript",
        "wscript.exe",
        "cscript",
        "cscript.exe",
        "node",
        "node.exe",
        "mshta",
        "mshta.exe",
    };

    private static readonly string[] ScriptExtensions =
    [
        ".bat",
        ".cmd",
        ".ps1",
        ".sh",
        ".py",
        ".vbs",
        ".js",
        ".pl",
        ".rb",
    ];

    private static readonly string[] DownloadNames =
    [
        "xmaker",
        "xmaker.exe",
        "downloader",
        "downloader.exe",
    ];

    private static readonly string[] DownloadExtensions =
    [
        ".xm",
        ".dcf",
    ];

    private static readonly string[] DownloadWords =
    [
        "download",
        "flash",
        "burn",
        "erase",
        "autostart",
    ];

    private static readonly char[] TokenSeparators =
    [
        ' ',
        '\t',
        '\r',
        '\n',
        '"',
        '\'',
        ';',
        '|',
        '&',
        '<',
        '>',
        '(',
        ')',
    ];

    private static readonly HashSet<string> RootChildren = new(StringComparer.Ordinal)
    {
        "FileVersion",
        "Project",
    };

    private static readonly HashSet<string> ProjectChildren = new(StringComparer.Ordinal)
    {
        "Option",
        "Build",
        "Unit",
        "Extensions",
        "Compiler",
        "Linker",
        "ResourceCompiler",
        "ExtraCommands",
    };

    private static readonly HashSet<string> BuildChildren = new(StringComparer.Ordinal)
    {
        "Target",
        "Option",
        "Compiler",
        "Linker",
        "ResourceCompiler",
        "ExtraCommands",
    };

    private static readonly HashSet<string> TargetChildren = new(StringComparer.Ordinal)
    {
        "Option",
        "Compiler",
        "Linker",
        "ResourceCompiler",
        "ExtraCommands",
    };

    /// <summary>
    /// Inspects one synthetic or caller-supplied .cbp document. The target name is an exact,
    /// explicitly selected identifier; there is no Debug or first-target fallback.
    /// </summary>
    internal static AbProjectInspectionResult Inspect(string? xml, string? requestedTarget)
    {
        if (xml is null || !IsSafeName(requestedTarget))
        {
            return Failure(AbInspectionCodes.InvalidArgument);
        }

        // For valid UTF-16, UTF-8 bytes are never fewer than UTF-16 code units. Reject obviously
        // oversized input before walking it a second time.
        if (xml.Length > MaxInputBytes)
        {
            return Failure(AbInspectionCodes.InputTooLarge);
        }

        int inputBytes;
        try
        {
            inputBytes = StrictUtf8.GetByteCount(xml);
        }
        catch (EncoderFallbackException)
        {
            return Failure(AbInspectionCodes.XmlInvalid);
        }

        if (inputBytes > MaxInputBytes)
        {
            return Failure(AbInspectionCodes.InputTooLarge, inputBytes);
        }

        if (string.IsNullOrWhiteSpace(xml))
        {
            return Failure(AbInspectionCodes.XmlEmpty, inputBytes);
        }

        // A DOCTYPE cannot be part of element content. Refuse it before the parser sees it, then
        // also configure the reader defensively. The scan may reject a DOCTYPE-shaped comment; that
        // false positive is acceptable for an offline safety gate.
        if (xml.Contains("<!DOCTYPE", StringComparison.Ordinal))
        {
            return Failure(AbInspectionCodes.XmlUnsafe, inputBytes);
        }

        XDocument document;
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
                IgnoreWhitespace = true,
                MaxCharactersInDocument = MaxInputBytes,
                MaxCharactersFromEntities = 0,
                CheckCharacters = true,
                CloseInput = true,
            };

            using var text = new StringReader(xml);
            using var reader = XmlReader.Create(text, settings);
            document = XDocument.Load(reader, LoadOptions.None);
        }
        catch (XmlException)
        {
            return Failure(AbInspectionCodes.XmlInvalid, inputBytes);
        }
        catch (ArgumentException)
        {
            return Failure(AbInspectionCodes.XmlInvalid, inputBytes);
        }

        XElement? root = document.Root;
        if (root is null)
        {
            return Failure(AbInspectionCodes.XmlInvalid, inputBytes);
        }

        if (!IsPlainElement(root, "CodeBlocks_project_file") || root.HasAttributes)
        {
            return Failure(AbInspectionCodes.UnsupportedRoot, inputBytes);
        }

        if (ValidateChildNames(root, RootChildren) is string rootChildError)
        {
            return Failure(rootChildError, inputBytes);
        }

        // ExtraCommands outside Project, Build or Target could hide a build hook in a place this
        // inspector does not understand. Likewise, hook-shaped Add/Mode elements outside
        // ExtraCommands are refused instead of silently ignored.
        if (HasMisplacedExtraCommands(root) || HasMisplacedHookElements(root))
        {
            return Failure(AbInspectionCodes.UnsupportedStructure, inputBytes);
        }

        XElement? project = null;
        foreach (XElement child in root.Elements())
        {
            if (!string.Equals(child.Name.LocalName, "Project", StringComparison.Ordinal))
            {
                continue;
            }

            if (project is not null)
            {
                return Failure(AbInspectionCodes.UnsupportedStructure, inputBytes);
            }

            project = child;
        }

        if (project is null)
        {
            return Failure(AbInspectionCodes.ProjectMissing, inputBytes);
        }

        if (project.HasAttributes)
        {
            return Failure(AbInspectionCodes.UnsupportedStructure, inputBytes);
        }

        if (ValidateChildNames(project, ProjectChildren) is string projectChildError)
        {
            return Failure(projectChildError, inputBytes);
        }

        if (ReadProjectName(project) is not { } projectName)
        {
            return Failure(
                HasProjectTitle(project) ? AbInspectionCodes.ProjectNameInvalid : AbInspectionCodes.ProjectNameMissing,
                inputBytes);
        }

        XElement? build = null;
        foreach (XElement child in project.Elements())
        {
            if (!string.Equals(child.Name.LocalName, "Build", StringComparison.Ordinal))
            {
                continue;
            }

            if (build is not null)
            {
                return Failure(AbInspectionCodes.UnsupportedStructure, inputBytes);
            }

            build = child;
        }

        if (build is null)
        {
            return Failure(AbInspectionCodes.BuildMissing, inputBytes);
        }

        if (build.HasAttributes)
        {
            return Failure(AbInspectionCodes.UnsupportedStructure, inputBytes);
        }

        if (ValidateChildNames(build, BuildChildren) is string buildChildError)
        {
            return Failure(buildChildError, inputBytes);
        }

        if (!TryFindSingle(project, "ExtraCommands", out XElement? projectExtra)
            || !TryFindSingle(build, "ExtraCommands", out XElement? buildExtra))
        {
            return Failure(AbInspectionCodes.UnsupportedStructure, inputBytes);
        }

        if (projectExtra is not null && buildExtra is not null)
        {
            return Failure(AbInspectionCodes.UnsupportedStructure, inputBytes);
        }

        XElement? projectHookContainer = projectExtra ?? buildExtra;
        AbHookProfile projectHooks = AbHookProfile.Empty;
        if (projectHookContainer is not null
            && ParseHookContainer(projectHookContainer, out projectHooks) is string projectHookError)
        {
            return Failure(projectHookError, inputBytes);
        }

        if (!TryReadCompilerId(project, out string? projectOptionCompiler)
            || !TryReadCompilerId(build, out string? buildOptionCompiler))
        {
            return Failure(AbInspectionCodes.UnsupportedStructure, inputBytes);
        }

        if (projectOptionCompiler is not null
            && buildOptionCompiler is not null
            && !string.Equals(projectOptionCompiler, buildOptionCompiler, StringComparison.Ordinal))
        {
            return Failure(AbInspectionCodes.UnsupportedStructure, inputBytes);
        }

        string? projectCompiler = projectOptionCompiler ?? buildOptionCompiler;

        List<XElement> targets = build.Elements()
            .Where(element => string.Equals(element.Name.LocalName, "Target", StringComparison.Ordinal))
            .ToList();

        if (targets.Count == 0)
        {
            return Failure(AbInspectionCodes.TargetsMissing, inputBytes);
        }

        if (targets.Count > MaxTargets)
        {
            return Failure(AbInspectionCodes.TargetLimitExceeded, inputBytes, targets.Count);
        }

        var targetNames = new List<string>(targets.Count);
        foreach (XElement target in targets)
        {
            foreach (XAttribute attribute in target.Attributes())
            {
                if (attribute.Name.Namespace != XNamespace.None
                    || !string.Equals(attribute.Name.LocalName, "title", StringComparison.Ordinal))
                {
                    return Failure(AbInspectionCodes.UnsupportedStructure, inputBytes, targets.Count);
                }
            }

            XAttribute? title = target.Attribute("title");
            if (title is null || string.IsNullOrWhiteSpace(title.Value))
            {
                return Failure(AbInspectionCodes.TargetBlank, inputBytes, targets.Count);
            }

            if (!IsSafeName(title.Value))
            {
                return Failure(AbInspectionCodes.TargetNameInvalid, inputBytes, targets.Count);
            }

            targetNames.Add(title.Value);
        }

        for (int left = 0; left < targetNames.Count; left++)
        {
            for (int right = left + 1; right < targetNames.Count; right++)
            {
                if (string.Equals(targetNames[left], targetNames[right], StringComparison.OrdinalIgnoreCase))
                {
                    return Failure(AbInspectionCodes.TargetDuplicate, inputBytes, targets.Count);
                }
            }
        }

        int selectedIndex = targetNames.FindIndex(
            name => string.Equals(name, requestedTarget, StringComparison.Ordinal));
        if (selectedIndex < 0)
        {
            return Failure(AbInspectionCodes.TargetNotFound, inputBytes, targets.Count);
        }

        XElement selectedTarget = targets[selectedIndex];
        string selectedName = targetNames[selectedIndex];

        if (ValidateChildNames(selectedTarget, TargetChildren) is string targetChildError)
        {
            return Failure(targetChildError, inputBytes, targets.Count);
        }

        if (!TryFindSingle(selectedTarget, "ExtraCommands", out XElement? targetExtra))
        {
            return Failure(AbInspectionCodes.UnsupportedStructure, inputBytes, targets.Count);
        }

        AbHookProfile targetHooks = AbHookProfile.Empty;
        if (targetExtra is not null
            && ParseHookContainer(targetExtra, out targetHooks) is string targetHookError)
        {
            return Failure(targetHookError, inputBytes, targets.Count);
        }

        if (!TryReadCompilerId(selectedTarget, out string? targetCompiler))
        {
            return Failure(AbInspectionCodes.UnsupportedStructure, inputBytes, targets.Count);
        }

        var outputValues = new List<string>();
        foreach (XElement option in selectedTarget.Elements()
                     .Where(element => string.Equals(element.Name.LocalName, "Option", StringComparison.Ordinal)))
        {
            XAttribute? output = option.Attribute("output");
            if (output is not null)
            {
                outputValues.Add(output.Value);
            }
        }

        if (outputValues.Count > 1)
        {
            return Failure(AbInspectionCodes.OutputPathAmbiguous, inputBytes, targets.Count);
        }

        string? outputRelativePath = null;
        bool outputDeclared = outputValues.Count == 1;
        if (outputDeclared)
        {
            if (ValidateOutputPath(outputValues[0], out outputRelativePath) is string outputError)
            {
                return Failure(outputError, inputBytes, targets.Count);
            }
        }

        AbProjectFindings findings = ComposeFindings(projectHooks, targetHooks, outputDeclared);

        return new AbProjectInspectionResult(
            AbInspectionCodes.Ok,
            true,
            projectName,
            selectedName,
            ClassifyTarget(selectedName),
            projectCompiler,
            targetCompiler,
            outputRelativePath,
            projectHooks,
            targetHooks,
            findings,
            targets.Count,
            inputBytes,
            RequiresManualReview: true,
            StaticAnalysisOnly: true);
    }

    private static AbProjectInspectionResult Failure(string code, int? inputBytes = null, int targetCount = 0) =>
        new(
            code,
            false,
            null,
            null,
            null,
            null,
            null,
            null,
            AbHookProfile.Empty,
            AbHookProfile.Empty,
            AbProjectFindings.None,
            targetCount,
            inputBytes,
            RequiresManualReview: true,
            StaticAnalysisOnly: true);

    private static bool IsPlainElement(XElement element, string localName) =>
        element.Name.Namespace == XNamespace.None
        && string.Equals(element.Name.LocalName, localName, StringComparison.Ordinal);

    private static string? ValidateChildNames(XElement parent, HashSet<string> allowed)
    {
        foreach (XElement child in parent.Elements())
        {
            if (child.Name.Namespace != XNamespace.None || !allowed.Contains(child.Name.LocalName))
            {
                return AbInspectionCodes.UnsupportedStructure;
            }
        }

        return null;
    }

    private static bool HasMisplacedExtraCommands(XElement root)
    {
        foreach (XElement element in root.DescendantsAndSelf())
        {
            if (!IsPlainElement(element, "ExtraCommands"))
            {
                continue;
            }

            XElement? parent = element.Parent;
            if (parent is null
                || !(IsPlainElement(parent, "Project")
                     || IsPlainElement(parent, "Build")
                     || IsPlainElement(parent, "Target")))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasMisplacedHookElements(XElement root)
    {
        foreach (XElement element in root.DescendantsAndSelf())
        {
            bool hookShaped = IsPlainElement(element, "Mode")
                ? element.Attribute("after") is not null
                : IsPlainElement(element, "Add")
                  && (element.Attribute("before") is not null || element.Attribute("after") is not null);

            if (!hookShaped)
            {
                continue;
            }

            XElement? parent = element.Parent;
            if (parent is null || !IsPlainElement(parent, "ExtraCommands"))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryFindSingle(XElement parent, string localName, out XElement? match)
    {
        match = null;
        foreach (XElement child in parent.Elements())
        {
            if (!string.Equals(child.Name.LocalName, localName, StringComparison.Ordinal))
            {
                continue;
            }

            if (match is not null)
            {
                match = null;
                return false;
            }

            match = child;
        }

        return true;
    }

    private static bool HasProjectTitle(XElement project) =>
        project.Elements()
            .Where(element => string.Equals(element.Name.LocalName, "Option", StringComparison.Ordinal))
            .Any(option => option.Attribute("title") is not null);

    private static string? ReadProjectName(XElement project)
    {
        string? title = null;
        foreach (XElement option in project.Elements()
                     .Where(element => string.Equals(element.Name.LocalName, "Option", StringComparison.Ordinal)))
        {
            XAttribute? attribute = option.Attribute("title");
            if (attribute is null)
            {
                continue;
            }

            if (title is not null && !string.Equals(title, attribute.Value, StringComparison.Ordinal))
            {
                return null;
            }

            title = attribute.Value;
        }

        return IsSafeName(title) ? title : null;
    }

    private static bool TryReadCompilerId(XElement parent, out string? compiler)
    {
        compiler = null;
        foreach (XElement option in parent.Elements()
                     .Where(element => string.Equals(element.Name.LocalName, "Option", StringComparison.Ordinal)))
        {
            XAttribute? attribute = option.Attribute("compiler");
            if (attribute is null)
            {
                continue;
            }

            if (!CompilerIdPattern.IsMatch(attribute.Value))
            {
                return false;
            }

            if (compiler is not null && !string.Equals(compiler, attribute.Value, StringComparison.Ordinal))
            {
                return false;
            }

            compiler = attribute.Value;
        }

        return true;
    }

    private static string? ParseHookContainer(XElement container, out AbHookProfile profile)
    {
        profile = AbHookProfile.Empty;
        if (container.HasAttributes)
        {
            return AbInspectionCodes.UnsupportedStructure;
        }

        int beforeCount = 0;
        int afterCount = 0;
        bool hasUnknownMacro = false;
        bool hasScriptReference = false;
        bool hasPotentialDownloadReference = false;

        foreach (XNode node in container.Nodes())
        {
            if (node is XText text && !string.IsNullOrWhiteSpace(text.Value))
            {
                return AbInspectionCodes.UnsupportedStructure;
            }
        }

        foreach (XElement child in container.Elements())
        {
            if (child.Name.Namespace != XNamespace.None || child.HasElements)
            {
                return AbInspectionCodes.UnsupportedStructure;
            }

            switch (child.Name.LocalName)
            {
                case "Mode":
                {
                    foreach (XAttribute attribute in child.Attributes())
                    {
                        if (attribute.Name.Namespace != XNamespace.None
                            || !string.Equals(attribute.Name.LocalName, "after", StringComparison.Ordinal))
                        {
                            return AbInspectionCodes.UnsupportedStructure;
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(child.Value))
                    {
                        return AbInspectionCodes.UnsupportedStructure;
                    }

                    continue;
                }

                case "Add":
                {
                    foreach (XAttribute attribute in child.Attributes())
                    {
                        if (attribute.Name.Namespace != XNamespace.None
                            || !(string.Equals(attribute.Name.LocalName, "before", StringComparison.Ordinal)
                                 || string.Equals(attribute.Name.LocalName, "after", StringComparison.Ordinal)))
                        {
                            return AbInspectionCodes.UnsupportedStructure;
                        }
                    }

                    XAttribute? before = child.Attribute("before");
                    XAttribute? after = child.Attribute("after");

                    // Exactly one of before/after is required. Both or neither is ambiguous.
                    if ((before is null) == (after is null))
                    {
                        return AbInspectionCodes.UnsupportedStructure;
                    }

                    if (!string.IsNullOrWhiteSpace(child.Value))
                    {
                        return AbInspectionCodes.UnsupportedStructure;
                    }

                    string command = (before ?? after)!.Value;
                    if (string.IsNullOrWhiteSpace(command))
                    {
                        return AbInspectionCodes.UnsupportedStructure;
                    }

                    if (before is not null)
                    {
                        beforeCount++;
                    }
                    else
                    {
                        afterCount++;
                    }

                    HookSignals signals = AnalyzeHook(command);
                    hasUnknownMacro |= signals.HasUnknownMacro;
                    hasScriptReference |= signals.HasScriptReference;
                    hasPotentialDownloadReference |= signals.HasPotentialDownloadReference;
                    continue;
                }

                default:
                    return AbInspectionCodes.UnsupportedStructure;
            }
        }

        profile = new AbHookProfile(
            beforeCount,
            afterCount,
            hasUnknownMacro,
            hasScriptReference,
            hasPotentialDownloadReference);
        return null;
    }

    private static HookSignals AnalyzeHook(string command)
    {
        bool hasUnknownMacro = false;
        bool hasScriptReference = false;
        bool hasPotentialDownloadReference = false;

        foreach (string token in command.Split(TokenSeparators, StringSplitOptions.RemoveEmptyEntries))
        {
            string fileName = LastPathSegment(token);
            if (fileName.Length == 0)
            {
                continue;
            }

            if (ScriptInterpreters.Contains(fileName))
            {
                hasScriptReference = true;
            }

            foreach (string extension in ScriptExtensions)
            {
                if (fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                {
                    hasScriptReference = true;
                    break;
                }
            }

            foreach (string name in DownloadNames)
            {
                if (string.Equals(fileName, name, StringComparison.OrdinalIgnoreCase))
                {
                    hasPotentialDownloadReference = true;
                    break;
                }
            }

            foreach (string extension in DownloadExtensions)
            {
                if (fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                {
                    hasPotentialDownloadReference = true;
                    break;
                }
            }

            foreach (string word in DownloadWords)
            {
                if (fileName.Contains(word, StringComparison.OrdinalIgnoreCase))
                {
                    hasPotentialDownloadReference = true;
                    break;
                }
            }
        }

        if (ContainsUnknownMacro(command))
        {
            hasUnknownMacro = true;
        }

        return new HookSignals(hasUnknownMacro, hasScriptReference, hasPotentialDownloadReference);
    }

    private static bool ContainsUnknownMacro(string value)
    {
        foreach (Match match in CodeBlocksMacroPattern.Matches(value))
        {
            string name = match.Groups["name"].Value;
            if (name.Length is 0 or > 64 || !KnownMacros.Contains(name))
            {
                return true;
            }
        }

        // Windows-style environment variables are never resolved by this inspector.
        if (WindowsVariablePattern.IsMatch(value))
        {
            return true;
        }

        foreach (Match match in ShellVariablePattern.Matches(value))
        {
            string name = match.Groups["name"].Value;
            if (name.Length > 64 || !KnownMacros.Contains(name))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsAnyMacro(string value) =>
        CodeBlocksMacroPattern.IsMatch(value)
        || WindowsVariablePattern.IsMatch(value)
        || ShellVariablePattern.IsMatch(value);

    private static string LastPathSegment(string token)
    {
        int separator = token.LastIndexOfAny(['\\', '/']);
        return separator >= 0 ? token[(separator + 1)..] : token;
    }

    private static string? ValidateOutputPath(string value, out string? normalized)
    {
        normalized = null;

        if (value.Length == 0 || value.Length > MaxOutputPathLength)
        {
            return AbInspectionCodes.OutputPathUnsafe;
        }

        if (!string.Equals(value, value.Trim(), StringComparison.Ordinal))
        {
            return AbInspectionCodes.OutputPathUnsafe;
        }

        // Rooted, drive-qualified and UNC forms are refused before macro classification.
        if (value[0] is '\\' or '/' || value.Contains(':'))
        {
            return AbInspectionCodes.OutputPathUnsafe;
        }

        if (ContainsAnyMacro(value))
        {
            return AbInspectionCodes.OutputPathUnresolved;
        }

        string[] segments = value.Split(['\\', '/'], StringSplitOptions.None);
        foreach (string segment in segments)
        {
            if (segment.Length == 0
                || segment.Length > MaxPathSegmentLength
                || string.Equals(segment, ".", StringComparison.Ordinal)
                || string.Equals(segment, "..", StringComparison.Ordinal))
            {
                return AbInspectionCodes.OutputPathUnsafe;
            }

            // Windows resolves device aliases even inside directories and before extensions.
            string stem = segment.Split('.', 2)[0].TrimEnd(' ').ToUpperInvariant();
            if (stem is "NUL" or "CON" or "PRN" or "AUX" or "CONIN$" or "CONOUT$" ||
                (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
                    && "123456789¹²³".Contains(stem[3])))
                return AbInspectionCodes.OutputPathUnsafe;

            if (segment[^1] is ' ' or '.')
            {
                return AbInspectionCodes.OutputPathUnsafe;
            }

            foreach (char character in segment)
            {
                if (char.IsControl(character)
                    || character is '<' or '>' or ':' or '"' or '|' or '?' or '*')
                {
                    return AbInspectionCodes.OutputPathUnsafe;
                }
            }
        }

        normalized = string.Join('/', segments);
        return null;
    }

    private static bool IsSafeName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxNameLength)
        {
            return false;
        }

        if (!string.Equals(value, value.Trim(), StringComparison.Ordinal)
            || string.Equals(value, ".", StringComparison.Ordinal)
            || string.Equals(value, "..", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (char character in value)
        {
            if (char.IsControl(character) || character is '\\' or '/' or ':')
            {
                return false;
            }
        }

        return true;
    }

    private static AbTargetKind ClassifyTarget(string targetName)
    {
        if (string.Equals(targetName, "Debug", StringComparison.OrdinalIgnoreCase))
        {
            return AbTargetKind.Debug;
        }

        if (string.Equals(targetName, "Release", StringComparison.OrdinalIgnoreCase))
        {
            return AbTargetKind.Release;
        }

        return AbTargetKind.Custom;
    }

    private static AbProjectFindings ComposeFindings(
        AbHookProfile projectHooks,
        AbHookProfile targetHooks,
        bool outputDeclared)
    {
        AbProjectFindings findings = AbProjectFindings.None;

        if (projectHooks.BeforeCount > 0)
        {
            findings |= AbProjectFindings.ProjectPreBuildHook;
        }

        if (projectHooks.AfterCount > 0)
        {
            findings |= AbProjectFindings.ProjectPostBuildHook;
        }

        if (targetHooks.BeforeCount > 0)
        {
            findings |= AbProjectFindings.TargetPreBuildHook;
        }

        if (targetHooks.AfterCount > 0)
        {
            findings |= AbProjectFindings.TargetPostBuildHook;
        }

        if (projectHooks.HasUnknownMacro || targetHooks.HasUnknownMacro)
        {
            findings |= AbProjectFindings.UnknownMacro;
        }

        if (projectHooks.HasScriptReference || targetHooks.HasScriptReference)
        {
            findings |= AbProjectFindings.IndirectScriptReference;
        }

        if (projectHooks.HasPotentialDownloadReference || targetHooks.HasPotentialDownloadReference)
        {
            findings |= AbProjectFindings.PotentialDownloadReference;
        }

        if (projectHooks.HasHooks || targetHooks.HasHooks)
        {
            // Every hook body remains unclassified: this inspector never parses it into an
            // executable command and never proves what the hook does.
            findings |= AbProjectFindings.UnknownHookBehavior;
        }
        else
        {
            findings |= AbProjectFindings.NoBuildHooks;
        }

        if (!outputDeclared)
        {
            findings |= AbProjectFindings.OutputNotDeclared;
        }

        return findings;
    }

    private readonly record struct HookSignals(
        bool HasUnknownMacro,
        bool HasScriptReference,
        bool HasPotentialDownloadReference);
}
