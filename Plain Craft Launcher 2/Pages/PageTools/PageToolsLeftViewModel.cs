using PCL.Core.App;
using PCL.Core.Link.Lobby;
using PCL.Core.ViewModel;

namespace PCL;

/// <summary>工具页面左侧导航栏的视图模型。</summary>
public class PageToolsLeftViewModel : ViewModelBase
{
    /// <summary>
    ///     联机大厅是否可用。
    /// </summary>
    public static bool IsLobbyAvailable =>
        LobbyInfoProvider.IsSelfHosted || LobbyInfoProvider.HasUpstreamServers;

    public bool IsHiddenPage(bool isGameLinkChecked, bool isTestChecked, bool isForceShow)
    {
        var hide = Config.Preference.Hide;
        var isHiddenPage = isGameLinkChecked && hide.ToolsGameLink || isTestChecked && hide.ToolsTest;
        return isForceShow ? false : isHiddenPage;
    }

    public FormMain.PageSubType ResolveInitialPageId()
    {
        // 联机大厅不可用时，不把首页定位到该页面
        if (!IsLobbyAvailable) return FormMain.PageSubType.ToolsTest;
        var hide = Config.Preference.Hide;
        if (!hide.ToolsGameLink) return FormMain.PageSubType.ToolsGameLink;
        if (!hide.ToolsTest) return FormMain.PageSubType.ToolsTest;
        return FormMain.PageSubType.ToolsGameLink;
    }
}
