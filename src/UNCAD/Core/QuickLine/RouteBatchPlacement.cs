namespace UNCAD.Core.QuickLine
{
    /// <summary>把单回路轴网原点还原到全厂坐标。标高平移只做一次，保留线路已有的 BL+ 和柜体抬高。</summary>
    public sealed class RouteBatchPlacement
    {
        private RouteBatchPlacement() { }

        public double NumberMm { get; private set; }
        public double LetterMm { get; private set; }
        public double ElevationShift { get; private set; }
        public bool IncreasingNumbers { get; private set; }
        public bool IncreasingLetters { get; private set; }
        public bool Precise { get; private set; }

        internal static RouteBatchPlacement From(QuickLineOrbitPreviewModel model, QuickLineColumnGrid grid)
        {
            var slab = model.Floors?.UpstreamSlab;
            if (!model.DirectionResolved || grid?.DirectionResolved != true || slab == null ||
                !QuickLineAxisGridPlanner.TryParseAxis(model.UpstreamAxisLabel, out var axis, model.AxisLayout))
                return null;
            // One local grid may be rotated or reflected. Use the exact fitted grid,
            // including any axis-only shift, instead of re-anchoring the endpoint.
            return new RouteBatchPlacement
            {
                NumberMm = model.AxisLayout.Numbers.Position(axis.Number),
                LetterMm = model.AxisLayout.Letters.Position(axis.LetterIndex),
                ElevationShift = slab.ElevationMillimetres - slab.SceneZ,
                IncreasingNumbers = grid.NumbersIncreaseWithAxis,
                IncreasingLetters = grid.LettersIncreaseWithAxis,
                Precise = model.Location?.CanAnchor == true && slab.ElevationKnown
            };
        }
    }
}
