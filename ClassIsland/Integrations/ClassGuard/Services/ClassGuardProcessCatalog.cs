using ClassGuard.Models;

namespace ClassGuard.Services;

internal sealed record ClassGuardBuiltInProcess(
    string DisplayName,
    IReadOnlyList<string> ProcessNames,
    Func<ClassGuardSettings, bool> IsEnabled);

internal static class ClassGuardProcessCatalog
{
    public static IReadOnlyList<ClassGuardBuiltInProcess> BuiltInProcesses { get; } =
    [
        // 同时覆盖 Windows 与 Linux 客户端的实际进程名。
        new("QQ", ["QQ", "qq", "linuxqq"], settings => settings.CheckQQ),
        new("微信", ["WeChat", "Weixin", "wechat", "weixin", "wechat-qt", "wechatweb"], settings => settings.CheckWeChat),
        new("企业微信", ["WXWork", "wxwork", "wecom", "wework"], settings => settings.CheckWeCom),
        new("飞书", ["Feishu", "feishu", "Lark", "lark", "bytedance-feishu"], settings => settings.CheckFeishu)
    ];
}
