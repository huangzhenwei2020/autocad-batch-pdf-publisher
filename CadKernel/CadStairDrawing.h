#pragma once
#include "Core/Entity/DimensionEntity.hpp"
#include "Core/Entity/LineEntity.hpp"
#include "Core/Entity/TextEntity.hpp"
#include "Core/GeomKernel/PolylineOps.hpp"
#include "Scene/HatchPatternLibrary.h"
#include "Document/ClipboardTransfer.h"
#include <algorithm>
#include <array>
#include <limits>
#include <span>

namespace WanluoStair
{
    using namespace MiniCAD;
    enum Kind { Linework, Path, Lettering, Dimension, Hatch, Outline };
    enum Role { General, Tread, Section, Hidden, Wall, Handrail, Text, Measure, Fill, Break, Axis };
    struct Primitive
    {
        int kind, start, count, role, option, text;
        double size, angle;
    };

    struct Drawing
    {
        std::shared_ptr<Scene> styles = std::make_shared<Scene>();
        std::vector<std::unique_ptr<Entity>> entities;
        std::array<LayerID, 11> layers{};

        Drawing()
        {
            const std::array names{ "WL_楼梯_轮廓", "WL_楼梯_踏步", "WL_楼梯_剖面", "WL-楼梯侧面",
                "WL_剖面墙", "WL_扶手", "WL-注释-文字", "WL-注释-标注", "WL_楼梯_剖切填充", "WL_折断线", "A_DOTE" };
            const std::array<Math::Color4, 11> colors{ {
                {1,1,1,1}, {1,1,0,1}, {1,1,0,1}, {0,1,1,1}, {1,1,1,1}, {0,1,1,1},
                {1,1,0,1}, {0,1,0,1}, {.5f,.5f,.5f,1}, {0,1,0,1}, {1,0,0,1} } };
            auto& table = styles->GetLayerManager();
            for (size_t i = 0; i < names.size(); ++i)
            {
                layers[i] = table.AddLayer(names[i]);
                table.GetLayer(layers[i])->SetColor(colors[i]);
            }
            table.GetLayer(layers[Hidden])->SetLineType(styles->GetLineTypeTable().Add({"WL-楼梯虚线", "楼梯可见侧线", {100, -60}, 160, {}}));
            table.GetLayer(layers[Axis])->SetLineType(styles->GetLineTypeTable().Add({"WL-楼梯轴线", "轴线", {300, -55, 0, -55}, 410, {}}));
        }

        Object::ObjectID Next() { return styles->NextObjectID(); }
        void Add(std::unique_ptr<Entity> entity, int role)
        {
            entity->SetLayerId(layers.at(role));
            entities.push_back(std::move(entity));
        }

        void AddPath(std::vector<Math::Point3> points, int role, double width)
        {
            if (points.size() < 2) return;
            auto path = std::make_unique<PolylineEntity>(Next(), std::move(points));
            path->SetWidth(width);
            Add(std::move(path), role);
        }
    };

    inline MiniCAD::Polyline ClosedPath(std::span<const Math::Point3> points)
    {
        std::vector<Math::Point3> vertices(points.begin(), points.end());
        if (vertices.front() != vertices.back()) vertices.push_back(vertices.front());
        return MiniCAD::Polyline(std::move(vertices));
    }

    inline double SignedArea(const MiniCAD::Polyline& ring)
    {
        const auto origin = ring.Points.front();
        double twice = 0;
        for (int i = 0; i < ring.SegCount(); ++i)
        {
            const auto a = ring.SegStart(i) - origin, b = ring.SegEnd(i) - origin;
            twice += a.x * b.y - a.y * b.x;
        }
        return twice * .5;
    }

    inline double DistanceToEdge(const Math::Point3& point, const Math::Point3& a, const Math::Point3& b)
    {
        const auto edge = b - a;
        const double square = edge.x * edge.x + edge.y * edge.y;
        if (square < 1e-12) return std::hypot(point.x - a.x, point.y - a.y);
        const double t = std::clamp(((point.x - a.x) * edge.x + (point.y - a.y) * edge.y) / square, 0., 1.);
        return std::hypot(point.x - a.x - t * edge.x, point.y - a.y - t * edge.y);
    }

    inline void AddOutline(Drawing& drawing, const MiniCAD::Polyline& boundary,
        std::span<const Math::Point3> openEdges, double width, int role)
    {
        using MiniCAD::PolylineOps::Offset;
        const double area = SignedArea(boundary);
        auto profile = Offset(boundary, std::copysign(width * .5, area));
        if (profile.SegCount() < 3 || profile.Points.front() != profile.Points.back() ||
            !(std::abs(SignedArea(profile)) < std::abs(area)) || SignedArea(profile) * area <= 0)
            profile = boundary;

        std::vector<bool> skipped(profile.SegCount());
        for (int i = 0; i < profile.SegCount(); ++i)
        {
            const auto a = profile.SegStart(i), b = profile.SegEnd(i);
            const Math::Point3 middle{(a.x + b.x) * .5, (a.y + b.y) * .5, a.z};
            const auto delta = b - a;
            double nearest = (std::numeric_limits<double>::infinity)();
            double parallel = nearest;
            for (size_t j = 0; j < openEdges.size(); j += 2)
            {
                const auto end = openEdges[j + 1] - openEdges[j];
                const double distance = DistanceToEdge(middle, openEdges[j], openEdges[j + 1]);
                nearest = std::min(nearest, distance);
                const double lengths = std::hypot(delta.x, delta.y) * std::hypot(end.x, end.y);
                if (lengths > 1e-12 && std::abs(delta.x * end.y - delta.y * end.x) < .001 * lengths)
                    parallel = std::min(parallel, distance);
            }
            skipped[i] = nearest <= 1.25 * width + 1 && parallel - nearest < .001;
        }
        const auto gap = std::find(skipped.begin(), skipped.end(), true);
        if (gap == skipped.end())
        {
            drawing.AddPath(std::move(profile.Points), role, width);
            return;
        }
        const size_t count = skipped.size(), first = std::distance(skipped.begin(), gap) + 1;
        std::vector<Math::Point3> run;
        for (size_t step = 0; step < count; ++step)
        {
            const size_t segment = (first + step) % count;
            if (skipped[segment])
            {
                drawing.AddPath(std::move(run), role, width);
                run.clear();
            }
            else
            {
                if (run.empty()) run.push_back(profile.Points[segment]);
                run.push_back(profile.Points[segment + 1]);
            }
        }
    }

    inline void AddPrimitive(Drawing& drawing, const Primitive& item, std::span<const Math::Point3> points,
        std::string_view text, const char* patternFolder)
    {
        const auto role = item.role;
        switch (item.kind)
        {
        case Linework:
            if (points.size() == 2 && points[0] != points[1])
            {
                auto line = std::make_unique<LineEntity>(drawing.Next(), points[0], points[1]);
                if (item.option) line->GetAttr().LineType = drawing.styles->GetLayerManager().GetLayer(drawing.layers[Hidden])->GetLineType();
                drawing.Add(std::move(line), role);
            }
            break;
        case Path:
            drawing.AddPath({points.begin(), points.end()}, role, item.size);
            break;
        case Lettering:
            if (points.size() == 1 && item.size > 0 && !text.empty())
            {
                auto label = std::make_unique<TextEntity>(drawing.Next(), points.front(), std::string(text), static_cast<float>(item.size));
                label->SetAlignment(item.option, 0);
                drawing.Add(std::move(label), role);
            }
            break;
        case Dimension:
            if (points.size() == 3 && item.size > 0)
            {
                DimStyle style;
                style.TextHeight = 2.5 * item.size; style.ArrowSize = 2. * item.size;
                style.ExtLineExtend = 1.5 * item.size; style.ExtLineOffset = .8 * item.size;
                style.TextGap = .8 * item.size; style.Terminator = DimTerminator::Oblique;
                auto dimension = DimensionEntity::MakeLinear(drawing.Next(), points[0], points[1], points[2], item.angle, style);
                dimension->SetTextOverride(std::string(text));
                drawing.Add(std::move(dimension), role);
            }
            break;
        case Hatch:
            if (points.size() >= 3 && item.size > 0)
            {
                auto& library = HatchPatternLibrary::Instance();
                if (!library.Find(text) && patternFolder && text.find_first_of("/\\:") == std::string_view::npos)
                    library.LoadFile(std::string(patternFolder) + "/" + std::string(text) + ".pat");
                const auto* pattern = library.Find(text);
                if (!pattern) pattern = library.Find("ANSI31");
                auto hatch = std::make_unique<HatchEntity>(drawing.Next(), ClosedPath(points), *pattern);
                hatch->SetScale(item.size); hatch->SetAngle(item.angle);
                drawing.Add(std::move(hatch), role);
            }
            break;
        case Outline:
            if (item.option >= 3 && static_cast<size_t>(item.option) <= points.size() &&
                (points.size() - item.option) % 2 == 0 && item.size > 0)
                AddOutline(drawing, ClosedPath(points.first(item.option)), points.subspan(item.option), item.size, role);
            break;
        default: throw std::invalid_argument("未知的楼梯大样实体类型。");
        }
    }
}
