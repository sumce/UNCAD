using System;
using System.Collections.Generic;
using UNCAD.Core.QuickLine;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class RouteEndpointBlockPlannerTests
    {
        [Fact]
        public void Plan_MovesUpstreamAndDeviceClustersByExactEndpointDisplacement()
        {
            var endpoints = new[]
            {
                new MovedRouteEndpoint("0", "L1:S",
                    new QuickLinePoint(1000, 1000), new QuickLinePoint(700, 900), true),
                new MovedRouteEndpoint("0", "L1:E",
                    new QuickLinePoint(2000, 1000), new QuickLinePoint(2600, 1000), false),
                new MovedRouteEndpoint("0", "L2:S",
                    new QuickLinePoint(2000, 1000), new QuickLinePoint(2600, 1000), false),
                new MovedRouteEndpoint("0", "L2:E",
                    new QuickLinePoint(2000, 2000), new QuickLinePoint(2600, 2500), true)
            };

            var blocks = new[]
            {
                new EndpointBlockCandidate("UP_INFO", EndpointBlockRole.Upstream,
                    new QuickLinePoint(850, 920)),
                new EndpointBlockCandidate("UP_AXIS", EndpointBlockRole.Upstream,
                    new QuickLinePoint(700, 820)),
                new EndpointBlockCandidate("DEV_BOX", EndpointBlockRole.Device,
                    new QuickLinePoint(2100, 2120)),
                new EndpointBlockCandidate("RUANGUAN", EndpointBlockRole.Device,
                    new QuickLinePoint(2040, 2040)),
                // Block far outside 5000mm threshold must stay untouched.
                new EndpointBlockCandidate("FAR_DEV", EndpointBlockRole.Device,
                    new QuickLinePoint(15000, 15000))
            };

            List<EndpointBlockMove> moves = RouteEndpointBlockPlanner.Plan(
                endpoints, blocks);

            Assert.Equal(4, moves.Count);
            EndpointBlockMove upInfo = Assert.Single(moves, m => m.BlockId == "UP_INFO");
            EndpointBlockMove upAxis = Assert.Single(moves, m => m.BlockId == "UP_AXIS");
            Assert.Equal(-300.0, upInfo.DeltaX, 3);
            Assert.Equal(-100.0, upInfo.DeltaY, 3);
            Assert.Equal(-300.0, upAxis.DeltaX, 3);
            Assert.Equal(-100.0, upAxis.DeltaY, 3);

            EndpointBlockMove devBox = Assert.Single(moves, m => m.BlockId == "DEV_BOX");
            EndpointBlockMove ruanguan = Assert.Single(moves, m => m.BlockId == "RUANGUAN");
            Assert.Equal(600.0, devBox.DeltaX, 3);
            Assert.Equal(500.0, devBox.DeltaY, 3);
            Assert.Equal(600.0, ruanguan.DeltaX, 3);
            Assert.Equal(500.0, ruanguan.DeltaY, 3);
        }

        [Fact]
        public void Plan_ShortSegmentPairsOppositeEndsByRoleWithoutCollapsingBothOntoOneEnd()
        {
            var endpoints = new[]
            {
                new MovedRouteEndpoint("0", "S1:S",
                    new QuickLinePoint(0, 0), new QuickLinePoint(-200, 0), true),
                new MovedRouteEndpoint("0", "S1:E",
                    new QuickLinePoint(300, 0), new QuickLinePoint(800, 0), true)
            };

            // Device block is slightly closer to S than E on a short 300mm segment,
            // yet Upstream+Device pair minimization places Upstream on S and Device on E.
            var blocks = new[]
            {
                new EndpointBlockCandidate("UP", EndpointBlockRole.Upstream,
                    new QuickLinePoint(20, 100)),
                new EndpointBlockCandidate("DEV", EndpointBlockRole.Device,
                    new QuickLinePoint(120, -100))
            };

            List<EndpointBlockMove> moves = RouteEndpointBlockPlanner.Plan(
                endpoints, blocks);

            EndpointBlockMove upMove = Assert.Single(moves, m => m.BlockId == "UP");
            EndpointBlockMove devMove = Assert.Single(moves, m => m.BlockId == "DEV");
            Assert.Equal(-200.0, upMove.DeltaX, 3);
            Assert.Equal(500.0, devMove.DeltaX, 3);
        }
    }
}
