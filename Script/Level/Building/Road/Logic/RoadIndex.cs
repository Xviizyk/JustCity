using System;
using System.Collections.Generic;

namespace JustCity.Script.Level.Building.Road.Logic;

public class RoadIndex
{
    public struct Entry
    {
        public int Section;
        public int Index;
    }

    private const double CellSize = 48.0;
    private readonly Dictionary<long, List<Entry>> cells = [];
    public readonly List<(int Section, int Index)> OpenEnds = [];

    private static long Key(int cx, int cy)
    {
        return ((long)cx << 32) | (uint)cy;
    }

    private static int Cell(double v)
    {
        return (int)Math.Floor(v / CellSize);
    }

    public static bool IsOpenStart(LaneSection s)
    {
        return !s.ContinuesFrom.HasValue && !s.JunctionIdAtStart.HasValue && !s.IntersectionIdAtStart.HasValue;
    }

    public static bool IsOpenEnd(LaneSection s)
    {
        return !s.ContinuesTo.HasValue && !s.JunctionIdAtEnd.HasValue && !s.IntersectionIdAtEnd.HasValue;
    }

    public void Build(WorldState world)
    {
        cells.Clear();
        OpenEnds.Clear();
        foreach (LaneSection s in world.LaneSections.Values)
        {
            for (int i = 0; i < s.Points.Count; i++)
            {
                LanePoint p = s.Points[i];
                long key = Key(Cell(p.X), Cell(p.Y));
                if (!cells.TryGetValue(key, out List<Entry> list))
                {
                    list = [];
                    cells[key] = list;
                }
                list.Add(new Entry { Section = s.Id, Index = i });
            }
            if (s.Points.Count < 2) continue;
            if (IsOpenStart(s)) OpenEnds.Add((s.Id, 0));
            if (IsOpenEnd(s)) OpenEnds.Add((s.Id, s.Points.Count - 1));
        }
    }

    public void Query(double x, double y, double radius, List<Entry> output)
    {
        int x0 = Cell(x - radius), x1 = Cell(x + radius), y0 = Cell(y - radius), y1 = Cell(y + radius);
        for (int cx = x0; cx <= x1; cx++) for (int cy = y0; cy <= y1; cy++) if (cells.TryGetValue(Key(cx, cy), out List<Entry> list)) output.AddRange(list);
    }

    public bool Nearest(WorldState world, double x, double y, double radius, out int section, out int index, out double distance)
    {
        section = -1;
        index = -1;
        distance = double.MaxValue;
        List<Entry> found = [];
        Query(x, y, radius, found);
        foreach (Entry e in found)
        {
            if (!world.LaneSections.TryGetValue(e.Section, out LaneSection s) || e.Index >= s.Points.Count) continue;
            LanePoint p = s.Points[e.Index];
            double d = Math.Sqrt((p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y));
            if (d >= distance || d > radius) continue;
            distance = d;
            section = e.Section;
            index = e.Index;
        }
        return section >= 0;
    }
}
