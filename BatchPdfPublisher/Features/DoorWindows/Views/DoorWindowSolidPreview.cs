using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using BatchPdfPublisher.BuildingModel;
using BatchPdfPublisher.Models;

namespace BatchPdfPublisher.Views
{
    internal sealed class DoorWindowSolidPreview : Border
    {
        private readonly OrthographicCamera _camera = new OrthographicCamera();
        private readonly Model3DGroup _model = new Model3DGroup();
        private double _yaw, _pitch, _width = 1, _distance = 1000;
        private Point? _pointer;
        private Point3D _center;
        private Vector3D _pan;
        private bool _hasModel;

        internal DoorWindowSolidPreview()
        {
            var viewport = new Viewport3D { Camera = _camera, IsHitTestVisible = false, ClipToBounds = true };
            var lighting = new Model3DGroup();
            lighting.Children.Add(new AmbientLight(Color.FromRgb(135, 145, 158)));
            lighting.Children.Add(new DirectionalLight(Colors.White, new Vector3D(-2, -3, -5)));
            lighting.Children.Add(_model);
            viewport.Children.Add(new ModelVisual3D { Content = lighting });
            Child = viewport;
            Background = DoorWindowDivisionCanvas.Brush("#121D28");
            ClipToBounds = true;
            Fit();
        }

        internal void ShowItem(DoorWindowScheduleItem item)
        {
            var isDoor = (item.ElevationType ?? "").Contains("门");
            var opening = new OpeningModel { Id = "opening", HostWallId = "host", Code = "preview", Kind = isDoor ? "门" : "窗",
                Width = item.Width, Height = item.Height, Offset = item.Width / 2 };
            var type = new OpeningTypeModel
            {
                Code = opening.Code, Width = item.Width, Height = item.Height, ElevationType = item.ElevationType,
                DivisionPreset = item.DivisionPreset, OpeningMode = item.OpeningMode, CustomCellLayout = item.CustomCellLayout,
                HasOuterFrame = item.HasOuterFrame, OuterFrameWidth = item.OuterFrameWidth, HasMullion = item.HasMullion,
                MullionWidth = item.MullionWidth, HasInstallationGap = item.HasInstallationGap, InstallationGap = item.InstallationGap,
                DoorFrameType = item.DoorFrameType, DoorFrameWidth = item.DoorFrameWidth, DoorPlacement = item.DoorPlacement,
                DoorEdgeDistance = item.DoorEdgeDistance, Material = item.Material, BayLeftSide = item.BayLeftSide,
                BayRightSide = item.BayRightSide, BayLeftDepth = item.BayLeftDepth, BayRightDepth = item.BayRightDepth,
                BayLeftCellLayout = item.BayLeftCellLayout, BayRightCellLayout = item.BayRightCellLayout,
                CustomColumnRatios = item.CustomColumnRatios, CustomRowRatios = item.CustomRowRatios,
                CustomColumnWidths = item.CustomColumnWidths, CustomRowHeights = item.CustomRowHeights,
                CellOpeningModes = item.CellOpeningModes
            };
            var document = new BuildingModelDocument();
            document.Storeys.Add(new StoreyModel { Id = "preview", Height = item.Height + 200 });
            document.Walls.Add(new WallModel { Id = "host", StoreyId = "preview", X2 = item.Width, Thickness = 200 });
            document.Openings.Add(opening);
            document.OpeningTypes.Add(type);
            var volume = BuildingVolumeBuilder.BuildOpeningParts(document);
            _model.Children.Clear();
            foreach (var group in volume.Faces.Where(face => face.Points.Count >= 3).GroupBy(face => face.Kind))
            {
                var mesh = new MeshGeometry3D();
                foreach (var face in group)
                {
                    var first = mesh.Positions.Count;
                    foreach (var corner in face.Points)
                    {
                        mesh.Positions.Add(new Point3D(corner.X, corner.Y, corner.Z));
                        mesh.Normals.Add(new Vector3D(face.NormalX, face.NormalY, face.NormalZ));
                    }
                    for (var i = 1; i < face.Points.Count - 1; i++)
                    {
                        mesh.TriangleIndices.Add(first);
                        mesh.TriangleIndices.Add(first + i);
                        mesh.TriangleIndices.Add(first + i + 1);
                    }
                }
                var color = group.Key == "glass" ? "#86B4C4" : group.Key == "door" ? "#AA937A" :
                    group.Key == "wall" || group.Key == "bay-cap" ? "#7895AD" : "#627582";
                var surface = new DiffuseMaterial(DoorWindowDivisionCanvas.Brush(color));
                var geometry = new GeometryModel3D(mesh, surface) { BackMaterial = surface };
                geometry.Freeze();
                _model.Children.Add(geometry);
            }
            _center = new Point3D(volume.Center.X, volume.Center.Y, volume.Center.Z);
            _distance = Math.Max(10, volume.Diagonal);
            if (!_hasModel) { Fit(); _hasModel = true; }
            else UpdateCamera();
        }

        internal void Fit()
        {
            _yaw = -.46; _pitch = .23; _pan = new Vector3D();
            var aspect = ActualHeight > 0 && ActualWidth > 0 ? ActualWidth / ActualHeight : 1;
            var bounds = _model.Bounds;
            _width = _distance;
            if (!bounds.IsEmpty)
            {
                var look = -Heading();
                var right = Vector3D.CrossProduct(look, new Vector3D(0, 0, 1));
                right.Normalize();
                var up = Vector3D.CrossProduct(right, look);
                var horizontal = 0d;
                var vertical = 0d;
                foreach (var x in new[] { bounds.X, bounds.X + bounds.SizeX })
                    foreach (var y in new[] { bounds.Y, bounds.Y + bounds.SizeY })
                        foreach (var z in new[] { bounds.Z, bounds.Z + bounds.SizeZ })
                        {
                            var delta = new Point3D(x, y, z) - _center;
                            horizontal = Math.Max(horizontal, Math.Abs(Vector3D.DotProduct(delta, right)));
                            vertical = Math.Max(vertical, Math.Abs(Vector3D.DotProduct(delta, up)));
                        }
                _width = Math.Max(horizontal, vertical * aspect) * 2.35;
            }
            UpdateCamera();
        }

        private Vector3D Heading() => new Vector3D(
            Math.Cos(_pitch) * Math.Sin(_yaw), -Math.Cos(_pitch) * Math.Cos(_yaw), Math.Sin(_pitch));

        private void UpdateCamera()
        {
            var heading = Heading();
            _camera.Position = _center + _pan + heading * (_distance * 2);
            _camera.LookDirection = -heading;
            _camera.UpDirection = new Vector3D(0, 0, 1);
            _camera.Width = Math.Max(1, _width);
        }

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            _pointer = e.GetPosition(this);
            CaptureMouse();
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!_pointer.HasValue) return;
            var point = e.GetPosition(this);
            var delta = point - _pointer.Value;
            _pointer = point;
            if (e.LeftButton == MouseButtonState.Pressed)
            {
                _yaw -= delta.X * .012;
                _pitch = Math.Max(-1.4, Math.Min(1.4, _pitch + delta.Y * .012));
            }
            else if (e.RightButton == MouseButtonState.Pressed || e.MiddleButton == MouseButtonState.Pressed)
            {
                var right = Vector3D.CrossProduct(_camera.LookDirection, _camera.UpDirection);
                right.Normalize();
                var up = Vector3D.CrossProduct(right, _camera.LookDirection);
                up.Normalize();
                _pan += (-delta.X * right + delta.Y * up) * (_width / Math.Max(1, ActualWidth));
            }
            UpdateCamera();
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            _width = Math.Max(_distance / 20, Math.Min(_distance * 20, _width * Math.Pow(1.15, -e.Delta / 120d)));
            UpdateCamera();
            e.Handled = true;
        }

        protected override void OnMouseUp(MouseButtonEventArgs e) { _pointer = null; ReleaseMouseCapture(); }
        protected override void OnLostMouseCapture(MouseEventArgs e) { _pointer = null; base.OnLostMouseCapture(e); }
    }
}
