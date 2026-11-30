using PCL.Core.App.Region;

namespace PCL.UI.Bridges;

/// <summary>区域限制诊断。下载等功能继续执行。</summary>
public sealed class RestrictedFeaturesBridge : IRestrictedFeatures
{
    public bool IsRestricted => false;

    public bool Check(string feature)
    {
        var assessment = _Assess();
        if (assessment.IsRestricted)
            LauncherCommon.Log($"[RegionPolicy] 功能 {feature} 已放行。原判定原因：{assessment.Reason}");
        return true;
    }

    public void ThrowIfRestricted(string feature) { }

    private static RegionAssessment _Assess()
    {
#if DEBUG || DEBUGCI
        return new RegionAssessment(RegionClassification.Other, "debug-build");
#else
        return RegionPolicy.Evaluate(RegionPolicy.ReadWindowsSignals());
#endif
    }
}