using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.QuickLine;
using UNCAD.UI;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>U1U outputs a browser-independent geometry snapshot. U13D keeps the native viewport.</summary>
    [Collection("WpfUiSerial")]
    public sealed class FillOrbitPreviewWindowTests
    {
        /// <summary>
        /// 3.8.0 样例：2F 上游 I-Line 盘 → 桥架 → 立管上 3F → 线管 → 设备，
        /// 上游 48/V、设备 37/V。lift 是整条线路离楼层的抬升量（插座盘 1000）。
        /// </summary>
        private static QuickLineOrbitPreviewModel FloorSampleModel(
            PreviewCabinetKind cabinet = PreviewCabinetKind.ILinePanel,
            double lift = 0.0)
        {
            return new QuickLineOrbitPreviewModel(new[]
            {
                new QuickLineOrbitPreviewSegment("s1",
                    new QuickLineSpatialPoint(0, 0, lift), new QuickLineSpatialPoint(14400, 0, lift),
                    QuickLineSpatialAxis.X, 14400, true, "14400mm",
                    new QuickLineOrbitPreviewChannel(400.0, false, false)),
                new QuickLineOrbitPreviewSegment("s2",
                    new QuickLineSpatialPoint(14400, 0, lift), new QuickLineSpatialPoint(14400, 4800, lift),
                    QuickLineSpatialAxis.Y, 4800, true, "4800mm",
                    new QuickLineOrbitPreviewChannel(400.0, false, false)),
                new QuickLineOrbitPreviewSegment("s3",
                    new QuickLineSpatialPoint(14400, 4800, lift), new QuickLineSpatialPoint(14400, 4800, 7800 + lift),
                    QuickLineSpatialAxis.Z, 7800, true, "7800mm"),
                new QuickLineOrbitPreviewSegment("s4",
                    new QuickLineSpatialPoint(14400, 4800, 7800 + lift), new QuickLineSpatialPoint(14400, 14400, 7800 + lift),
                    QuickLineSpatialAxis.Y, 9600, true, "9600mm",
                    new QuickLineOrbitPreviewChannel(null, false, true)),
                new QuickLineOrbitPreviewSegment("s5",
                    new QuickLineSpatialPoint(14400, 14400, 7800 + lift), new QuickLineSpatialPoint(4800, 14400, 7800 + lift),
                    QuickLineSpatialAxis.X, 9600, true, "9600mm")
            }, "上游 48/V ↔ 下游 37/V", new List<string>(), "48/V", "37/V",
                new QuickLineSpatialPoint(0, 0, lift),
                new QuickLineSpatialPoint(4800, 14400, 7800 + lift),
                directionResolved: true,
                hose: new QuickLineOrbitPreviewHose(2500.0, 100.0, "Ruanguan 块", false),
                floors: PreviewFloorPlan.Plan("2F", "3F", null,
                    PreviewReferenceLevels.Parse(PreviewReferenceLevels.DefaultList)),
                cabinetKind: cabinet,
                annotationRuns: new[]
                {
                    new QuickLineOrbitPreviewAnnotationRun(RouteAnnotationTextKind.Tray,
                        "梯形桥架400Wx200H", 19200.0, 400.0, new[] { "s1", "s2" }, "元数据"),
                    new QuickLineOrbitPreviewAnnotationRun(RouteAnnotationTextKind.Conduit,
                        "镀锌穿线管38mm", 9600.0, null, new[] { "s4" }, "元数据")
                });
        }


        [Fact]
        public void WebGeometry_CarriesWireframeFloorsLabelsAndRunDirections()
        {
            var data = QuickLineOrbitPreviewEnvelope.Build(FloorSampleModel());
            Assert.Equal(new[] { "2F", "3F" }, data.Floors.Select(x => x.Label));
            Assert.All(data.Floors, floor =>
            {
                Assert.NotEmpty(floor.GridLines);
                Assert.Equal(0, floor.GridLines.Count % 2);
            });
            Assert.Equal(2200, data.Cabinet.Height, 6);
            Assert.True(data.Cabinet.CenterX < 0);
            Assert.Equal(2500, data.Hose.LengthMillimetres, 6);
            Assert.Contains(data.RunLabels, r => r.Text.Contains("桥架") && r.Text.Contains("19.2"));
            Assert.Contains(data.RunLabels, r => r.Text.Contains("线管") && r.Text.Contains("9.6"));
            Assert.NotEmpty(data.AxisEdgeLabels);
            Assert.Equal(2, data.EndpointPins.Count);
            var riser = Assert.Single(data.SegmentLabels, x => x.Text == "7800mm");
            Assert.Equal(7800.0, riser.DirectionZ, 6);
            Assert.Equal(3900.0, riser.Z, 6);
            Assert.All(data.RunLabels.Concat(data.SegmentLabels), label =>
                Assert.True(label.DirectionX != 0 || label.DirectionY != 0 || label.DirectionZ != 0));
        }

        [Fact]
        public void WebGeometry_CabinetFollowsKindFloorAndRiserBase()
        {
            // D-059：I-Line 盘落地；插座盘离地 1 m；母线插接口按端点高度；
            // 端点段是向上的立管时，基础点取立管底。
            QuickLineOrbitPreviewEnvelope panel = QuickLineOrbitPreviewEnvelope.Build(
                FloorSampleModel(PreviewCabinetKind.ILinePanel));
            Assert.Equal(0.0, panel.Cabinet.BaseZ, 6);

            // 3.8.0.2：插座盘——抬的是整条线路（上游末端落在 2F 地面 + 1 m），
            // 方块只是占位：柜底与上游末端同高，柜下的支架把 1 m 空隙画出来。
            QuickLineOrbitPreviewEnvelope socket = QuickLineOrbitPreviewEnvelope.Build(
                FloorSampleModel(PreviewCabinetKind.SocketPanel, 1000.0));
            Assert.Equal(1000.0, socket.Cabinet.BaseZ, 6);
            Assert.Equal(1000.0, socket.Cabinet.Height, 6);
            Assert.Equal(0.0, socket.Cabinet.MountingFloorZ.Value, 6);
            Assert.Equal(1000.0, socket.Cabinet.Connection.Z, 6);
            Assert.Equal(1000.0, socket.Segments.Min(segment =>
                Math.Min(segment.Start.Z, segment.End.Z)), 6);
            // 占位方块按场景放大（几十米的楼层里真实尺寸只有十来个像素）。
            Assert.True(socket.Cabinet.SizeX > 600.0 || socket.Cabinet.SizeY > 600.0,
                "placeholder footprint is scaled up: " + socket.Cabinet.SizeX
                + " x " + socket.Cabinet.SizeY);
            Assert.Equal(1000, socket.Cabinet.BaseZ - socket.Cabinet.MountingFloorZ.Value, 6);
            QuickLineOrbitPreviewEnvelope plug = QuickLineOrbitPreviewEnvelope.Build(
                FloorSampleModel(PreviewCabinetKind.BusPlugBox));
            Assert.Equal(0.0 - 350.0, plug.Cabinet.BaseZ, 6);

            // 立管起点：上游端点在立管顶（2200），楼层定不出来 → 基础点取立管底。
            var riser = new QuickLineOrbitPreviewModel(new[]
            {
                new QuickLineOrbitPreviewSegment("up",
                    new QuickLineSpatialPoint(0, 0, 0), new QuickLineSpatialPoint(0, 0, 2200),
                    QuickLineSpatialAxis.Z, 2200, true, "2200mm"),
                new QuickLineOrbitPreviewSegment("run",
                    new QuickLineSpatialPoint(0, 0, 2200), new QuickLineSpatialPoint(4800, 0, 2200),
                    QuickLineSpatialAxis.X, 4800, true, "4800mm")
            }, "摘要", new List<string>(), "48/V", "48/W",
                new QuickLineSpatialPoint(0, 0, 2200),
                new QuickLineSpatialPoint(4800, 0, 2200),
                directionResolved: true, cabinetKind: PreviewCabinetKind.ILinePanel);
            QuickLineOrbitPreviewEnvelope riserEnvelope =
                QuickLineOrbitPreviewEnvelope.Build(riser);
            Assert.Equal(0.0, riserEnvelope.Cabinet.BaseZ, 6);
            // 柜子放在立管顶上那根水平段的反方向（−X 一侧），不在立管正上方。
            Assert.True(riserEnvelope.Cabinet.CenterX < 0.0);
            Assert.Equal(0.0, riserEnvelope.Cabinet.CenterY, 6);

            Assert.Equal(PreviewCabinetKind.None, PreviewCabinet.KindOf(""));
            Assert.Equal(PreviewCabinetKind.ILinePanel, PreviewCabinet.KindOf("I-Line盘"));
            Assert.Equal(PreviewCabinetKind.SocketPanel, PreviewCabinet.KindOf("插座盘"));
            Assert.Equal(PreviewCabinetKind.BusPlugBox, PreviewCabinet.KindOf("母线插接口"));
            Assert.Null(QuickLineOrbitPreviewEnvelope.Build(
                FloorSampleModel(PreviewCabinetKind.None)).Cabinet);
        }

        [Fact]
        public void BatchSceneAdapter_BuildsSceneAndPanelFromFeatureEnvelope()
        {
            // U13D 字典信封（QuickLine3dPreviewFeature 构造形态）→ 原生场景：
            // 路由管/节点球/方向标记/轴位线齐备；面板数据（回路/桥架/图框/诊断）
            // 与标签自动显隐口径（批量 ≤24 段显示）对齐退役页面。
            var envelope = new Dictionary<string, object>
            {
                ["type"] = "initialize",
                ["schemaVersion"] = 2,
                ["mode"] = "batch",
                ["scene"] = new Dictionary<string, object>
                {
                    ["rootNodeId"] = "F1_N1",
                    ["projectionMode"] = "Auto",
                    ["nodes"] = new object[]
                    {
                        new Dictionary<string, object>
                        {
                            ["id"] = "F1_N1",
                            ["position"] = new Dictionary<string, object>
                                { ["x"] = 0.0, ["y"] = 0.0, ["z"] = 0.0 }
                        },
                        new Dictionary<string, object>
                        {
                            ["id"] = "F1_N2",
                            ["position"] = new Dictionary<string, object>
                                { ["x"] = 4800.0, ["y"] = 0.0, ["z"] = 0.0 }
                        }
                    },
                    ["segments"] = new object[]
                    {
                        new Dictionary<string, object>
                        {
                            ["id"] = "F1_s1", ["frameLabel"] = "M1",
                            ["circuitName"] = "设备A",
                            ["startNodeId"] = "F1_N1", ["endNodeId"] = "F1_N2",
                            ["routeGroupId"] = "F1_R0", ["axis"] = "X",
                            ["distanceMm"] = 4800.0
                        }
                    },
                    ["directionMarkers"] = new object[]
                    {
                        new Dictionary<string, object>
                        {
                            ["kind"] = "downstream", ["title"] = "下游",
                            ["axis"] = "48/W",
                            ["position"] = new Dictionary<string, object>
                                { ["x"] = 0.0, ["y"] = 0.0, ["z"] = 0.0 }
                        },
                        new Dictionary<string, object>
                        {
                            ["kind"] = "upstream", ["title"] = "上游",
                            ["axis"] = "49/X",
                            ["position"] = new Dictionary<string, object>
                                { ["x"] = 0.0, ["y"] = 4800.0, ["z"] = 0.0 }
                        }
                    },
                    ["diagnostics"] = new object[] { "测试诊断" }
                },
                ["frames"] = new object[]
                {
                    new Dictionary<string, object>
                    {
                        ["id"] = "F1", ["machineId"] = "M1",
                        ["deviceName"] = "设备A",
                        ["upstreamAxis"] = "49/X", ["downstreamAxis"] = "48/W",
                        ["offsetXMillimetres"] = 0.0, ["offsetYMillimetres"] = 0.0
                    }
                },
                ["bridges"] = new object[]
                {
                    new Dictionary<string, object>
                    {
                        ["frameId"] = "F1", ["spec"] = "梯形桥架200Wx100H",
                        ["lengthMm"] = 9600.0, ["lengthM"] = 9.6,
                        ["associated"] = true
                    }
                },
                ["axisGrid"] = new Dictionary<string, object>
                {
                    ["upstreamAxis"] = "49/X", ["downstreamAxis"] = "48/W",
                    ["spacingMillimetres"] = 4800.0,
                    ["spacingDescription"] = PlantAxisLayout.Default.Description,
                    ["numericMarks"] = new object[]
                    {
                        new Dictionary<string, object>
                            { ["label"] = "48", ["offsetMillimetres"] = 0.0 },
                        new Dictionary<string, object>
                            { ["label"] = "49", ["offsetMillimetres"] = 4800.0 }
                    },
                    ["alphabeticMarks"] = new object[]
                    {
                        new Dictionary<string, object>
                            { ["label"] = "W", ["offsetMillimetres"] = 0.0 },
                        new Dictionary<string, object>
                            { ["label"] = "X", ["offsetMillimetres"] = 4800.0 }
                    },
                    ["diagnostics"] = new object[0]
                },
                ["metadata"] = new Dictionary<string, object>
                {
                    ["frameCount"] = 1, ["routeFrameCount"] = 1
                },
                ["diagnostics"] = new object[] { "测试诊断" }
            };

            QuickLine3dBatchScene batch = QuickLine3dBatchScene.Build(envelope);
            Assert.NotNull(batch);
            Assert.True(batch.BatchMode);
            QuickLine3dScene scene = batch.Scene;
            Assert.True(scene.Orthographic, "U13D 批量页是正交投影");
            Assert.Contains(scene.Primitives,
                primitive => primitive.Group == QuickLine3dSceneGroupKind.Routes);
            Assert.Contains(scene.Primitives,
                primitive => primitive.Group == QuickLine3dSceneGroupKind.Direction);
            Assert.Equal("数字轴 4.8 / 9.6 m · 字母轴 4.8 m", batch.Spacing);
            Assert.Equal(4, scene.Primitives.Count(
                primitive => primitive.Group == QuickLine3dSceneGroupKind.Grid));
            // 路由聚合标签（1 条路由）+ 端点方向标签×2 + 轴位标签 + 罗盘×4。
            Assert.Equal(1, scene.Labels.Count(label => label.Kind == "route"));
            Assert.Equal(2, scene.Labels.Count(label =>
                label.Kind == "directionDown" || label.Kind == "directionUp"));
            var axes = scene.Labels.Where(label => label.Kind == "axis").ToArray();
            Assert.Equal(3, axes.Length);
            Assert.Contains(axes, label => label.Text == "48/W" && label.X == 0 && label.Y == 0);
            Assert.Contains(axes, label => label.Text == "49/W" && label.X == 4800 && label.Y == 0);
            Assert.Contains(axes, label => label.Text == "48/X" && label.X == 0 && label.Y == 4800);
            Assert.Equal(4, scene.Labels.Count(label => label.Kind == "compass"));
            // 面板：回路/桥架/图框各 1 行 + 诊断文案。
            Assert.Equal("多图框", batch.MachineId);
            Assert.Single(batch.Routes);
            Assert.Contains("设备A", batch.Routes[0].Title, StringComparison.Ordinal);
            Assert.Contains("4800", batch.Routes[0].Distance, StringComparison.Ordinal);
            Assert.Single(batch.Bridges);
            Assert.True(batch.Bridges[0].Associated);
            Assert.Single(batch.Frames);
            Assert.Contains("测试诊断", batch.Diagnostics);
            Assert.Equal("已载入多图框只读预览", batch.StatusText);
            // 批量且 ≤24 段 → 标签默认显示。
            Assert.True(batch.ShowRouteLabels);
            Assert.True(batch.ShowDirectionLabels);
        }

        [Fact]
        public void BatchSceneAdapter_NullAndEmptyInputsReturnNull()
        {
            Assert.Null(QuickLine3dBatchScene.Build(null));
            Assert.Null(QuickLine3dBatchScene.Build(
                new Dictionary<string, object>()));
            Assert.Null(QuickLine3dBatchScene.Build(
                new Dictionary<string, object>
                {
                    ["scene"] = new Dictionary<string, object>
                    {
                        ["nodes"] = new object[0]
                    }
                }));
        }

        [Fact]
        public void BatchWindow_HidesEmptyInformationSections()
        {
            WpfStaRunner.Run(delegate
            {
                var window = new QuickLine3dWindow(new Dictionary<string, object>
                {
                    ["mode"] = "batch",
                    ["scene"] = new Dictionary<string, object>
                    {
                        ["nodes"] = new object[]
                        {
                            new Dictionary<string, object>
                            {
                                ["id"] = "N1",
                                ["position"] = new Dictionary<string, object>
                                {
                                    ["x"] = 0.0, ["y"] = 0.0, ["z"] = 0.0
                                }
                            }
                        },
                        ["segments"] = new object[0],
                        ["directionMarkers"] = new object[0],
                        ["diagnostics"] = new object[0]
                    },
                    ["axisGrid"] = new Dictionary<string, object>(),
                    ["metadata"] = new Dictionary<string, object>(),
                    ["bridges"] = new object[0],
                    ["frames"] = new object[0],
                    ["diagnostics"] = new object[0]
                });
                window.Show();
                Pump(2);

                Assert.Equal(Visibility.Collapsed, FindTextBlock(window, "回路").Visibility);
                Assert.Equal(Visibility.Collapsed, FindTextBlock(window, "桥架").Visibility);
                Assert.Equal(Visibility.Collapsed, FindTextBlock(window, "图框").Visibility);
                Assert.Equal(Visibility.Collapsed, FindTextBlock(window, "诊断").Visibility);
                window.Close();
            });
        }

        [Fact]
        public void ViewportControl_CursorZoomAndFullResetPreserveCameraContract()
        {
            WpfStaRunner.Run(() =>
            {
                var scene = new QuickLine3dScene { Diagonal = 4000, CameraDistance = 12000 };
                scene.AddTube(QuickLine3dSceneGroupKind.Routes, 0, 0, 0, 4000, 0, 0, 10, Colors.Red);
                var viewport = new QuickLine3dViewportControl();
                viewport.Measure(new Size(800, 600));
                viewport.Arrange(new Rect(0, 0, 800, 600));
                viewport.SetScene(scene);
                var camera = (PerspectiveCamera)viewport.Children.OfType<Viewport3D>().Single().Camera;
                Point3D original = camera.Position;
                Vector3D originalDirection = camera.LookDirection;
                viewport.OrbitBy(80, 40);
                Assert.Equal(originalDirection, camera.LookDirection);
                viewport.ZoomAt(new Point(400, 300), 0);
                Point3D cursorAnchor = CameraPlanePoint(camera, new Point(600, 200));
                viewport.ZoomAt(new Point(600, 200), 120);
                Assert.True((CameraPlanePoint(camera, new Point(600, 200)) - cursorAnchor).Length < 1e-6);
                Assert.NotEqual(originalDirection, camera.LookDirection);
                Assert.NotEqual(new Point3D(0, 0, 0), camera.Position + camera.LookDirection);
                Assert.True(camera.LookDirection.Length < originalDirection.Length);
                viewport.ResetCamera();
                Assert.True((camera.Position - original).Length < 1e-6);
                Assert.True((camera.LookDirection - originalDirection).Length < 1e-6);

                scene.Orthographic = true;
                scene.OrthoViewHeight = 6000;
                viewport.SetScene(scene);
                var ortho = (OrthographicCamera)viewport.Children.OfType<Viewport3D>().Single().Camera;
                double before = ortho.Width;
                cursorAnchor = CameraPlanePoint(ortho, new Point(600, 200));
                viewport.ZoomAt(new Point(600, 200), 120);
                Assert.True((CameraPlanePoint(ortho, new Point(600, 200)) - cursorAnchor).Length < 1e-6);
                Assert.True(ortho.Width < before);
                Assert.NotEqual(new Point3D(0, 0, 0), ortho.Position + ortho.LookDirection);
                viewport.ResetCamera();
                Assert.Equal(before, ortho.Width, 6);
                Assert.True(((ortho.Position + ortho.LookDirection) - new Point3D()).Length < 1e-6);
                viewport.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            });
        }

        private static Point3D CameraPlanePoint(ProjectionCamera camera, Point pixel)
        {
            Vector3D forward = camera.LookDirection;
            forward.Normalize();
            Vector3D right = Vector3D.CrossProduct(forward, camera.UpDirection);
            right.Normalize();
            Vector3D up = Vector3D.CrossProduct(right, forward);
            double width = camera is OrthographicCamera orthographic ? orthographic.Width
                : 2 * camera.LookDirection.Length
                    * Math.Tan(((PerspectiveCamera)camera).FieldOfView * Math.PI / 360);
            return camera.Position + camera.LookDirection
                + right * ((pixel.X - 400) * width / 800)
                + up * ((300 - pixel.Y) * width / 800);
        }

        [Fact]
        public void ViewportControl_CoalescesOrbitUntilRenderingAndStopsWhenIdle()
        {
            WpfStaRunner.Run(() =>
            {
                var viewport = new QuickLine3dViewportControl();
                viewport.SetScene(new QuickLine3dScene { Diagonal = 4000, CameraDistance = 12000 });
                var window = new Window { Content = viewport, Width = 800, Height = 600 };
                window.Show();
                Pump(2);
                var camera = (PerspectiveCamera)viewport.Children.OfType<Viewport3D>().Single().Camera;
                Vector3D original = camera.LookDirection;
                for (int i = 0; i < 50; i++) viewport.OrbitBy(1, 0);
                Assert.Equal(original, camera.LookDirection);
                Pump(3);
                Assert.NotEqual(original, camera.LookDirection);
                Vector3D rendered = camera.LookDirection;
                Pump(2);
                Assert.Equal(rendered, camera.LookDirection);
                window.Close();
            });
        }

        [Fact]
        public void ViewportControl_HiddenGeometryIsBuiltOnlyOnceWhenEnabled()
        {
            WpfStaRunner.Run(() =>
            {
                var scene = new QuickLine3dScene();
                scene.AddTube(QuickLine3dSceneGroupKind.Routes, 0, 0, 0, 100, 0, 0, 1, Colors.Red);
                scene.AddBox(QuickLine3dSceneGroupKind.Detail, 50, 0, 20, 100, 20, 20,
                    Colors.Gray, 1, Colors.Transparent);
                var viewport = new QuickLine3dViewportControl();
                viewport.SetScene(scene);
                int initial = viewport.TriangleCount;
                Assert.True(viewport.HasGroup(QuickLine3dSceneGroupKind.Detail));
                Assert.False(viewport.IsGroupVisible(QuickLine3dSceneGroupKind.Detail));
                viewport.SetGroupVisible(QuickLine3dSceneGroupKind.Detail, true);
                Assert.True(viewport.TriangleCount > initial);
                int built = viewport.TriangleCount;
                viewport.SetGroupVisible(QuickLine3dSceneGroupKind.Detail, false);
                viewport.SetGroupVisible(QuickLine3dSceneGroupKind.Detail, true);
                Assert.Equal(built, viewport.TriangleCount);
            });
        }

        [Fact]
        public void ViewportControl_TogglesGroupsAndLabelKinds()
        {
            WpfStaRunner.Run(delegate
            {
                var scene = new QuickLine3dScene { Diagonal = 4000.0 };
                scene.AddTube(QuickLine3dSceneGroupKind.Routes,
                    0, 0, 0, 4000, 0, 0, 10.0,
                    Color_FromRgb(0xE0, 0x6C, 0x00));
                scene.AddTube(QuickLine3dSceneGroupKind.Grid,
                    0, -500, 0, 0, 500, 0, 8.0,
                    Color_FromRgb(0x55, 0x60, 0x6E));
                scene.AddBox(QuickLine3dSceneGroupKind.Reference,
                    2000, 0, 0, 4000, 1000, 200, Color_FromRgb(0x7D, 0x93, 0xA6),
                    0.45, Color_FromRgb(0xAA, 0xB6, 0xC2));
                scene.AddTube(QuickLine3dSceneGroupKind.Detail,
                    0, 0, -400, 4000, 0, -400, 60.0,
                    Color_FromRgb(0xA5, 0xB2, 0xC3));
                scene.AddLabel(QuickLine3dSceneGroupKind.Routes, "mm",
                    "4000mm", 2000, 0, 100);
                scene.AddLabel(QuickLine3dSceneGroupKind.Grid, "axis",
                    "48", 0, -500, 0);
                scene.Centerx = 2000;
                scene.CameraDistance = 10000.0;
                scene.Near = 1.0;
                scene.Far = 1000000.0;

                var viewport = new QuickLine3dViewportControl();
                viewport.SetScene(scene);
                Viewport3D surface = viewport.Children.OfType<Viewport3D>().Single();
                Assert.All(surface.Children.OfType<ModelVisual3D>(),
                    visual => Assert.True(visual.Content.IsFrozen));
                Assert.Equal(3, viewport.MeshCount);
                Assert.Equal(2, viewport.LabelCount);
                Assert.True(viewport.IsGroupVisible(
                    QuickLine3dSceneGroupKind.Routes));
                // 结构组默认藏。
                Assert.False(viewport.IsGroupVisible(
                    QuickLine3dSceneGroupKind.Detail));
                viewport.SetGroupVisible(QuickLine3dSceneGroupKind.Grid, false);
                Assert.False(viewport.IsGroupVisible(
                    QuickLine3dSceneGroupKind.Grid));
                viewport.SetGroupVisible(QuickLine3dSceneGroupKind.Grid, true);
                Assert.True(viewport.IsGroupVisible(
                    QuickLine3dSceneGroupKind.Grid));
                // 标签种类过滤（U13D 路线/端点标签开关用同一入口）。
                viewport.SetLabelKindVisible("mm", false);
                viewport.SetLabelKindVisible("mm", true);
                viewport.ResetCamera();
            });
        }

        [Fact]
        public void ViewportControl_ShortRouteCanZoomOut()
        {
            WpfStaRunner.Run(delegate
            {
                var scene = new QuickLine3dScene();
                scene.AddTube(QuickLine3dSceneGroupKind.Routes, 0,0,0,10,0,0,1,Colors.Red);
                var viewport = new QuickLine3dViewportControl();
                viewport.SetScene(scene);
                var surface = viewport.Children.OfType<Viewport3D>().Single();
                var camera = (PerspectiveCamera)surface.Camera;
                double before = camera.LookDirection.Length;
                viewport.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice,
                    Environment.TickCount, -120) { RoutedEvent = Mouse.MouseWheelEvent });
                Assert.Equal(before * 1.15, camera.LookDirection.Length, 6);
            });
        }

        [Fact]
        public void ViewportControl_DefersHiddenLabelsAndUsesLowPolyNodes()
        {
            WpfStaRunner.Run(delegate
            {
                const int count = 1000;
                var scene = new QuickLine3dScene { Diagonal = 100000.0 };
                for (int index = 0; index < count; index++)
                {
                    scene.AddSphere(QuickLine3dSceneGroupKind.Routes,
                        index * 100.0, 0, 0, 20,
                        Color_FromRgb(0xE7, 0xEE, 0xF7));
                    scene.AddLabel(QuickLine3dSceneGroupKind.Routes, "route",
                        "route " + index, index * 100.0, 0, 0);
                }

                var viewport = new QuickLine3dViewportControl();
                viewport.SetScene(scene, new[] { "route" });

                Assert.Equal(count, viewport.LabelCount);
                Assert.Equal(0, viewport.MaterializedLabelCount);
                Assert.Equal(count * 8, viewport.TriangleCount);

                viewport.SetLabelKindVisible("route", true);
                Assert.Equal(count, viewport.MaterializedLabelCount);
            });
        }

        [Fact]
        public void ViewportControl_ProjectsAndCentersLabelsAtTheirAnchors()
        {
            WpfStaRunner.Run(delegate
            {
                Point3D eye = new Point3D(120, -90, 75);
                Point3D target = new Point3D(10, 20, 30);
                Matrix3D view = QuickLine3dViewportControl.CreateViewMatrix(
                    eye, target);
                Point3D cameraTarget = view.Transform(target);
                Point3D cameraEye = view.Transform(eye);
                Assert.Equal(0.0, cameraTarget.X, 6);
                Assert.Equal(0.0, cameraTarget.Y, 6);
                Assert.Equal(-(eye - target).Length, cameraTarget.Z, 6);
                Assert.Equal(0.0, cameraEye.X, 6);
                Assert.Equal(0.0, cameraEye.Y, 6);
                Assert.Equal(0.0, cameraEye.Z, 6);

                var scene = new QuickLine3dScene
                {
                    Diagonal = 4000.0,
                    Centerx = 2000.0,
                    CameraDistance = 10000.0,
                    Near = 1.0,
                    Far = 1000000.0
                };
                scene.AddTube(QuickLine3dSceneGroupKind.Routes,
                    0, 0, 0, 4000, 0, 0, 10,
                    Color_FromRgb(0xE0, 0x6C, 0x00));
                scene.AddLabel(QuickLine3dSceneGroupKind.Routes, "mm",
                    "4000mm", 2000, 0, 0);
                scene.AddLabel(QuickLine3dSceneGroupKind.Routes, "route",
                    "route A", 2000, 0, 0);
                scene.AddLabel(QuickLine3dSceneGroupKind.Routes, "route",
                    "route B", 2000, 0, 0);

                var viewport = new QuickLine3dViewportControl();
                var window = new Window
                {
                    Width = 420,
                    Height = 320,
                    Content = viewport,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = 20,
                    Top = 20
                };
                viewport.SetScene(scene);
                window.Show();
                Pump(3);

                Canvas labels = viewport.Children.OfType<Canvas>().Single();
                // D-059：U1U 窗格的标签是「牌子」（Border 包 TextBlock），U13D
                // 批量窗仍是裸 TextBlock——两种形态都认。
                FrameworkElement mm = FindLabelElement(labels, "4000mm");
                Assert.NotNull(mm);
                TranslateTransform mmPosition =
                    (TranslateTransform)mm.RenderTransform;
                Assert.Equal(viewport.ActualWidth / 2.0,
                    mmPosition.X + mm.DesiredSize.Width / 2.0, 1);
                Assert.Equal(viewport.ActualHeight / 2.0,
                    mmPosition.Y + mm.DesiredSize.Height / 2.0, 1);

                double[] routeCenters = LabelsWithPrefix(labels, "route ")
                    .Select(element =>
                    {
                        var position =
                            (TranslateTransform)element.RenderTransform;
                        return position.Y + element.DesiredSize.Height / 2.0;
                    }).ToArray();
                Assert.Equal(2, routeCenters.Length);
                Assert.True(Math.Abs(routeCenters[0] - routeCenters[1]) >= 15.0,
                    "重叠路线标签应保留屏幕避让偏移");
                window.Close();
            });
        }

        [Fact]
        public void ViewportControl_LineLabelsSitBesideTheirLineAlongItsDirection()
        {
            // 3.8.0.2：文字贴在线上——按线段在屏幕上的投影方向排字、固定在线旁，
            // 不再被防重叠推着乱跑。相机从 −Y 正对着看：X 向右、Z 向上。
            WpfStaRunner.Run(delegate
            {
                var scene = new QuickLine3dScene
                {
                    Diagonal = 8000.0,
                    Centerx = 3500.0,
                    Centery = 2000.0,
                    Centerz = 1500.0,
                    CameraDistance = 16000.0,
                    Near = 1.0,
                    Far = 1000000.0,
                    Orbitx = 0.0,
                    Orbitsy = -1.0,
                    Orbitz = 0.0
                };
                // 水平线（沿 X）：米数在线上方、桥架牌子在线下方，都水平排字。
                scene.AddTube(QuickLine3dSceneGroupKind.Routes,
                    0, 2000, 1000, 4000, 2000, 1000, 10,
                    Color_FromRgb(0xE0, 0x6C, 0x00));
                scene.AddLineLabel(QuickLine3dSceneGroupKind.Routes, "mm",
                    "4 m", 2000, 2000, 1000, 1, 0, 0);
                scene.AddLineLabel(QuickLine3dSceneGroupKind.Routes, "tray",
                    "桥架 400 · 4m", 2000, 2000, 1000, -1, 0, 0);
                // 竖线（沿 Z）：从下往上读（−90°），放在线的左侧。
                scene.AddTube(QuickLine3dSceneGroupKind.Routes,
                    7000, 2000, 0, 7000, 2000, 3000, 10,
                    Color_FromRgb(0xE0, 0x6C, 0x00));
                scene.AddLineLabel(QuickLine3dSceneGroupKind.Routes, "mm",
                    "3 m", 7000, 2000, 1500, 0, 0, 1);

                var viewport = new QuickLine3dViewportControl();
                var window = new Window
                {
                    Width = 420,
                    Height = 320,
                    Content = viewport,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = 20,
                    Top = 20
                };
                viewport.SetScene(scene);
                window.Show();
                Pump(3);

                Assert.True(viewport.TryGetLineLabel("4 m", out Point anchor,
                    out Point centre, out double angle));
                Assert.Equal(0.0, angle, 1);
                Assert.Equal(anchor.X, centre.X, 1);
                Assert.True(centre.Y < anchor.Y - 5.0,
                    "米数在线的上方一侧，实际 dy " + (centre.Y - anchor.Y));
                // 桥架牌子：同一根线，反方向给的也是同一条线 → 水平排字、线的下方。
                Assert.True(viewport.TryGetLineLabel("桥架 400 · 4m",
                    out Point trayAnchor, out Point trayCentre, out double trayAngle));
                Assert.Equal(0.0, trayAngle, 1);
                Assert.Equal(trayAnchor.X, trayCentre.X, 1);
                Assert.True(trayCentre.Y > trayAnchor.Y + 5.0,
                    "桥架牌子在线的下方一侧，实际 dy " + (trayCentre.Y - trayAnchor.Y));

                Assert.True(viewport.TryGetLineLabel("3 m", out Point riserAnchor,
                    out Point riserCentre, out double riserAngle));
                Assert.Equal(-90.0, riserAngle, 1);
                Assert.Equal(riserAnchor.Y, riserCentre.Y, 1);
                Assert.True(riserCentre.X < riserAnchor.X - 5.0,
                    "竖线的牌子在左侧，实际 dx " + (riserCentre.X - riserAnchor.X));
                window.Close();
            });
        }

        [Fact]
        public void ViewportControl_CollinearLineLabelsFlipToTheOtherSide()
        {
            // 同一条线上前后两段，牌子比线段还长：第二块的首选侧撞上了第一块，
            // 就翻到线的另一侧（仍然贴在这条线上）。
            WpfStaRunner.Run(delegate
            {
                var scene = new QuickLine3dScene
                {
                    Diagonal = 8000.0,
                    Centerx = 3000.0,
                    Centery = 2000.0,
                    Centerz = 1000.0,
                    CameraDistance = 6000.0,
                    Near = 1.0,
                    Far = 1000000.0,
                    Orbitx = 0.0,
                    Orbitsy = -1.0,
                    Orbitz = 0.0
                };
                scene.AddTube(QuickLine3dSceneGroupKind.Routes,
                    0, 2000, 1000, 1500, 2000, 1000, 10,
                    Color_FromRgb(0xE0, 0x6C, 0x00));
                scene.AddTube(QuickLine3dSceneGroupKind.Routes,
                    1500, 2000, 1000, 3000, 2000, 1000, 10,
                    Color_FromRgb(0xE0, 0x6C, 0x00));
                scene.AddLineLabel(QuickLine3dSceneGroupKind.Routes, "mm",
                    "first long label", 750, 2000, 1000, 1, 0, 0);
                scene.AddLineLabel(QuickLine3dSceneGroupKind.Routes, "mm",
                    "second long label", 2250, 2000, 1000, 1, 0, 0);

                var viewport = new QuickLine3dViewportControl();
                var window = new Window
                {
                    Width = 420,
                    Height = 320,
                    Content = viewport,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = 20,
                    Top = 20
                };
                viewport.SetScene(scene);
                window.Show();
                Pump(3);

                Assert.True(viewport.TryGetLineLabel("first long label",
                    out Point first, out Point firstCentre, out _));
                Assert.True(viewport.TryGetLineLabel("second long label",
                    out Point second, out Point secondCentre, out _));
                Assert.True(firstCentre.Y < first.Y, "第一块在线上方");
                Assert.True(secondCentre.Y > second.Y,
                    "第二块翻到线的下方，实际 dy " + (secondCentre.Y - second.Y));
                window.Close();
            });
        }

        [Fact]
        public void ViewportControl_CrowdedChipsStayVisible()
        {
            // 3.8.0.2：桥架整趟、楼层名这些牌子挤不下也照常显示（全撞时落在撞得
            // 最少的位置）——桥架牌子被藏起来会被当成「桥架没识别」。轴号边标
            // 数量多、是次要信息，照旧可以隐藏。
            WpfStaRunner.Run(delegate
            {
                var scene = new QuickLine3dScene
                {
                    Diagonal = 4000.0,
                    Centerx = 2000.0,
                    CameraDistance = 10000.0,
                    Near = 1.0,
                    Far = 1000000.0
                };
                scene.AddTube(QuickLine3dSceneGroupKind.Routes,
                    0, 0, 0, 4000, 0, 0, 10,
                    Color_FromRgb(0xE0, 0x6C, 0x00));
                for (int index = 1; index <= 14; index++)
                    scene.AddLabel(QuickLine3dSceneGroupKind.Routes, "mm",
                        index + "000mm", 2000, 0, 0);
                scene.AddLabel(QuickLine3dSceneGroupKind.Routes, "tray",
                    "桥架 400 · 19.2m", 2000, 0, 0);
                scene.AddLabel(QuickLine3dSceneGroupKind.Reference, "floor",
                    "3F  +7.80", 2000, 0, 0);

                var viewport = new QuickLine3dViewportControl();
                var window = new Window
                {
                    Width = 420,
                    Height = 320,
                    Content = viewport,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = 20,
                    Top = 20
                };
                viewport.SetScene(scene);
                window.Show();
                Pump(3);

                Canvas labels = viewport.Children.OfType<Canvas>().Single();
                foreach (string text in new[] { "桥架 400 · 19.2m", "3F  +7.80" })
                {
                    FrameworkElement chip = Assert.Single(LabelsWithText(labels, text));
                    Assert.Equal(Visibility.Visible, chip.Visibility);
                }
                window.Close();
            });
        }

        private static System.Windows.Media.Color Color_FromRgb(byte r, byte g,
            byte b)
        {
            return System.Windows.Media.Color.FromRgb(r, g, b);
        }

        /// <summary>标签叠加层里按文字找元素（裸 TextBlock 或包着它的牌子）。</summary>
        private static FrameworkElement FindLabelElement(Canvas layer, string text)
            => LabelsWithText(layer, text).FirstOrDefault();

        private static IEnumerable<FrameworkElement> LabelsWithText(Canvas layer,
            string text)
        {
            foreach (object child in layer.Children)
            {
                if (child is TextBlock block && block.Text == text)
                    yield return block;
                else if (child is Border border && border.Child is TextBlock inner
                    && inner.Text == text)
                    yield return border;
            }
        }

        private static IEnumerable<FrameworkElement> LabelsWithPrefix(Canvas layer,
            string prefix)
        {
            foreach (object child in layer.Children)
            {
                if (child is TextBlock block && block.Text.StartsWith(prefix,
                    StringComparison.Ordinal))
                    yield return block;
                else if (child is Border border && border.Child is TextBlock inner
                    && inner.Text.StartsWith(prefix, StringComparison.Ordinal))
                    yield return border;
            }
        }

        private static QuickLine3dViewportControl FindViewport(
            DependencyObject control)
        {
            foreach (object child in LogicalTreeHelper.GetChildren(control))
            {
                if (child is QuickLine3dViewportControl viewport) return viewport;
                if (child is DependencyObject node)
                {
                    QuickLine3dViewportControl nested = FindViewport(node);
                    if (nested != null) return nested;
                }
            }
            return null;
        }

        private static TextBlock FindTextBlock(DependencyObject control,
            string text)
        {
            foreach (object child in LogicalTreeHelper.GetChildren(control))
            {
                if (child is TextBlock block && block.Text == text) return block;
                if (child is DependencyObject nested)
                {
                    TextBlock match = FindTextBlock(nested, text);
                    if (match != null) return match;
                }
            }
            return null;
        }

    /// <summary>All WPF tests share a single STA dispatcher.</summary>
    internal static class WpfStaRunner
    {
        private static Dispatcher _dispatcher;

        private static void Ensure()
        {
            if (_dispatcher != null) return;
            using (var ready = new ManualResetEvent(false))
            {
                var thread = new Thread(new ThreadStart(delegate
                {
                    _dispatcher = Dispatcher.CurrentDispatcher;
                    ready.Set();
                    Dispatcher.Run();
                }));
                thread.SetApartmentState(ApartmentState.STA);
                thread.IsBackground = true;
                thread.Start();
                ready.WaitOne();
            }
        }

        public static void Run(Action body)
        {
            Ensure();
            Exception failure = null;
            _dispatcher.Invoke(delegate
            {
                try { body(); }
                catch (Exception ex) { failure = ex; }
            });
            if (failure != null) throw failure;
        }
    }

        private static void Pump(int rounds)
        {
            for (var i = 0; i < rounds; i++)
            {
                var frame = new DispatcherFrame();
                // WPF-UI TitleBar handles ContentRendered; drain it before tests
                // close a shown window, or its callback can target a dead HWND.
                Dispatcher.CurrentDispatcher.BeginInvoke(
                    DispatcherPriority.ApplicationIdle,
                    new Action(() => frame.Continue = false));
                Dispatcher.PushFrame(frame);
                Thread.Sleep(30);
            }
        }
    }
}
