using UNCAD.Core.Trace;

namespace UNCAD.Infra
{
    /// <summary>各图纸窗口在打开和重新读取时采集一份设置，连续定位期间不逐行访问注册表。</summary>
    internal sealed class ReviewSettings
    {
        internal const double DefaultWorkPadding = 22;
        internal const double DefaultSearchPadding = 200;
        internal const double MaxSearchPadding = 600;
        internal const double MaxWorkPadding = 150;

        internal ReviewSettings(TraceOptions trace, double workPadding, double searchPadding)
        {
            Trace = trace;
            WorkPadding = workPadding >= 5 && workPadding <= MaxWorkPadding ? workPadding : DefaultWorkPadding;
            SearchPadding = searchPadding >= 5 && searchPadding <= MaxSearchPadding ? searchPadding : DefaultSearchPadding;
        }

        internal TraceOptions Trace { get; }
        internal double WorkPadding { get; }
        internal double SearchPadding { get; }
        internal double WorkZoom => 1d + WorkPadding / 100d;
        internal double SearchZoom => 1d + SearchPadding / 100d;

        internal static ReviewSettings Current() => new ReviewSettings(
            new TraceOptions(
                Settings.GetDouble(ConfigKeys.TraceDeltaMm, TraceOptions.DefaultDeltaMm),
                Settings.GetBool(ConfigKeys.TraceCheckRoutes, true),
                Settings.GetBool(ConfigKeys.LocateCorners, true),
                Settings.GetDouble(ConfigKeys.TracePadding, TraceOptions.DefaultPadding)),
            Settings.GetDouble(ConfigKeys.WorkPadding, DefaultWorkPadding),
            Settings.GetDouble(ConfigKeys.SearchPadding, DefaultSearchPadding));
    }
}
