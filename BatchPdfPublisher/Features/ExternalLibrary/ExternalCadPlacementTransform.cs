using Autodesk.AutoCAD.Geometry;

namespace BatchPdfPublisher.Services
{
    internal readonly struct ExternalCadPlacementTransform
    {
        private enum BasePosition { Original, BottomLeft, BottomCenter, BottomRight, Center }
        private static readonly Matrix3d FlipX = Matrix3d.Mirroring(new Plane(Point3d.Origin, Vector3d.XAxis));
        private static readonly Matrix3d FlipY = Matrix3d.Mirroring(new Plane(Point3d.Origin, Vector3d.YAxis));
        private readonly BasePosition _basePosition;
        internal int Turns { get; }
        internal bool LeftRight { get; }
        internal bool UpDown { get; }

        internal ExternalCadPlacementTransform(int turns) : this(turns, false, false, BasePosition.Original) { }

        private ExternalCadPlacementTransform(int turns, bool leftRight, bool upDown, BasePosition basePosition)
        {
            Turns = (turns % 4 + 4) % 4;
            LeftRight = leftRight;
            UpDown = upDown;
            _basePosition = basePosition;
        }

        internal string BaseLabel
        {
            get
            {
                switch (_basePosition)
                {
                    case BasePosition.BottomLeft: return "左下";
                    case BasePosition.BottomCenter: return "下中";
                    case BasePosition.BottomRight: return "右下";
                    case BasePosition.Center: return "中心";
                    default: return "原基点";
                }
            }
        }

        internal ExternalCadPlacementTransform RotateClockwise() =>
            new ExternalCadPlacementTransform(ExternalCadPreview.NextClockwiseTurn(Turns), UpDown, LeftRight, _basePosition);

        internal ExternalCadPlacementTransform MirrorLeftRight() =>
            new ExternalCadPlacementTransform(Turns, !LeftRight, UpDown, _basePosition);

        internal ExternalCadPlacementTransform MirrorUpDown() =>
            new ExternalCadPlacementTransform(Turns, LeftRight, !UpDown, _basePosition);

        internal ExternalCadPlacementTransform CycleBase() =>
            new ExternalCadPlacementTransform(Turns, LeftRight, UpDown,
                _basePosition == BasePosition.Center ? BasePosition.BottomLeft : _basePosition + 1);

        internal Point3d Anchor(ExternalCadAsset asset)
        {
            if (_basePosition == BasePosition.Original) return asset.Base;
            var orientation = Orientation();
            var bounds = asset.Bounds;
            bounds.TransformBy(orientation);
            var min = bounds.MinPoint;
            var max = bounds.MaxPoint;
            var x = _basePosition == BasePosition.BottomLeft ? min.X
                : _basePosition == BasePosition.BottomRight ? max.X : (min.X + max.X) * .5;
            var y = _basePosition == BasePosition.Center ? (min.Y + max.Y) * .5 : min.Y;
            return new Point3d(x, y, asset.Base.Z).TransformBy(orientation.Inverse());
        }

        internal Matrix3d Matrix(Point3d target, Point3d anchor, double factor) =>
            Matrix3d.Displacement(target - Point3d.Origin) * Orientation()
                * Matrix3d.Scaling(factor, Point3d.Origin) * Matrix3d.Displacement(Point3d.Origin - anchor);

        private Matrix3d Orientation()
        {
            var x = ExternalCadPreview.Rotate(1, 0, Turns);
            var y = ExternalCadPreview.Rotate(0, 1, Turns);
            var matrix = Matrix3d.AlignCoordinateSystem(Point3d.Origin, Vector3d.XAxis, Vector3d.YAxis, Vector3d.ZAxis,
                Point3d.Origin, new Vector3d(x.X, x.Y, 0), new Vector3d(y.X, y.Y, 0), Vector3d.ZAxis);
            if (LeftRight) matrix = FlipX * matrix;
            if (UpDown) matrix = FlipY * matrix;
            return matrix;
        }
    }
}
