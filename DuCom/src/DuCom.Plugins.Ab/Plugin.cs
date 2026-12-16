using DuCom.Plugin;
using DuCom.Plugin.Dto;

namespace DuCom.Plugins.Ab;

public sealed class Plugin : DuComPlugin
{
    public const string Id = "com.ducom.ab-toolchain";
    public override Task<PluginActivation> ActivateAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var zh = Api?.Culture?.StartsWith("zh",StringComparison.OrdinalIgnoreCase) ?? true;
        return Task.FromResult(new PluginActivation
        {
            Menus = [new MenuContribution { ContributionId = "ab-project", Label = zh ? "中科蓝讯工具链" : "AB toolchain", CommandId = "ab-open", Order = 115 }]
        });
    }
}
