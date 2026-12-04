using System;
using System.Windows;
using DesktopPinWidget.Native;

namespace DesktopPinWidget.Services
{
    public struct GridRect
    {
        public int Col;
        public int Row;
        public int Cols;
        public int Rows;
    }

    public static class GridSnapService
    {
        public static Rect GridToScreenRect(GridRect g, DesktopGridMetrics m)
        {
            double x = m.OriginX + (g.Col * m.CellWidth);
            double y = m.OriginY + (g.Row * m.CellHeight);
            double w = Math.Max(1, g.Cols) * m.CellWidth;
            double h = Math.Max(1, g.Rows) * m.CellHeight;
            return new Rect(x, y, w, h);
        }

        public static GridRect SnapPositionToGrid(double screenLeft, double screenTop, int cols, int rows, DesktopGridMetrics m)
        {
            int c = (int)Math.Round((screenLeft - m.OriginX) / m.CellWidth);
            int r = (int)Math.Round((screenTop - m.OriginY) / m.CellHeight);
            return ClampGridRect(new GridRect { Col = c, Row = r, Cols = cols, Rows = rows }, m);
        }

        public static GridRect ClampGridRect(GridRect g, DesktopGridMetrics m)
        {
            int maxCols = Math.Max(1, m.MaxCols);
            int maxRows = Math.Max(1, m.MaxRows);

            int cols = Math.Max(1, Math.Min(g.Cols, maxCols));
            int rows = Math.Max(1, Math.Min(g.Rows, maxRows));
            int col = Math.Max(0, Math.Min(g.Col, maxCols - cols));
            int row = Math.Max(0, Math.Min(g.Row, maxRows - rows));

            return new GridRect { Col = col, Row = row, Cols = cols, Rows = rows };
        }

        /// <summary>
        /// Finds the nearest non-overlapping slot of size (desired.Cols x desired.Rows)
        /// that does not collide with any occupied desktop icon cell.
        /// </summary>
        public static bool FindNearestFreeSlot(GridRect desired, DesktopGridMetrics m, out GridRect result)
        {
            GridRect clamped = ClampGridRect(desired, m);
            if (!m.HasAnyOccupiedCell(clamped.Col, clamped.Row, clamped.Cols, clamped.Rows))
            {
                result = clamped;
                return true;
            }

            int maxStartCol = Math.Max(0, m.MaxCols - clamped.Cols);
            int maxStartRow = Math.Max(0, m.MaxRows - clamped.Rows);

            bool found = false;
            double bestDistSq = double.MaxValue;
            GridRect best = clamped;

            for (int c = 0; c <= maxStartCol; c++)
            {
                for (int r = 0; r <= maxStartRow; r++)
                {
                    if (m.HasAnyOccupiedCell(c, r, clamped.Cols, clamped.Rows))
                    {
                        continue;
                    }

                    double dc = c - clamped.Col;
                    double dr = r - clamped.Row;
                    double distSq = (dc * dc) + (dr * dr);
                    if (distSq < bestDistSq)
                    {
                        bestDistSq = distSq;
                        best = new GridRect { Col = c, Row = r, Cols = clamped.Cols, Rows = clamped.Rows };
                        found = true;
                    }
                }
            }

            result = best;
            return found;
        }

        /// <summary>
        /// Finds a non-overlapping slot near desired; if no slot of desired size fits on the desktop,
        /// shrinks the grid size until it fits without overlapping any desktop icon.
        /// </summary>
        public static GridRect FindBestFreeSlotWithShrink(GridRect desired, DesktopGridMetrics m)
        {
            GridRect candidate = ClampGridRect(desired, m);
            GridRect found;
            if (FindNearestFreeSlot(candidate, m, out found))
            {
                return found;
            }

            int cols = candidate.Cols;
            int rows = candidate.Rows;
            while (cols > 1 || rows > 1)
            {
                if (cols >= rows && cols > 1) cols--;
                else if (rows > 1) rows--;

                GridRect smaller = new GridRect
                {
                    Col = candidate.Col,
                    Row = candidate.Row,
                    Cols = cols,
                    Rows = rows
                };
                if (FindNearestFreeSlot(smaller, m, out found))
                {
                    return found;
                }
            }

            return candidate;
        }

        /// <summary>
        /// Strategy A: Given an image aspect ratio and current grid footprint,
        /// choose integer (Cols, Rows) that best matches the image aspect ratio
        /// while staying close to current visual area AND avoiding desktop icons.
        /// </summary>
        public static GridRect ComputeAutoAdaptedGrid(GridRect current, double imageAspectRatio, DesktopGridMetrics m, double targetAreaPx = 0)
        {
            if (imageAspectRatio <= 0.05 || double.IsNaN(imageAspectRatio) || double.IsInfinity(imageAspectRatio))
            {
                return FindBestFreeSlotWithShrink(current, m);
            }

            double currentAreaPx = targetAreaPx > 100
                ? targetAreaPx
                : (Math.Max(1, current.Cols) * m.CellWidth * Math.Max(1, current.Rows) * m.CellHeight);
            int maxCols = Math.Max(1, m.MaxCols);
            int maxRows = Math.Max(1, m.MaxRows);

            double centerCol = current.Col + (current.Cols / 2.0);
            double centerRow = current.Row + (current.Rows / 2.0);

            bool foundFree = false;
            GridRect bestFree = ClampGridRect(current, m);
            double bestFreeScore = double.MaxValue;

            for (int c = 1; c <= maxCols; c++)
            {
                for (int r = 1; r <= maxRows; r++)
                {
                    double w = c * m.CellWidth;
                    double h = r * m.CellHeight;
                    double ratio = w / h;
                    double area = w * h;

                    double ratioError = Math.Abs(Math.Log(ratio / imageAspectRatio));
                    double areaError = Math.Abs(Math.Log(area / currentAreaPx));

                    // Branch-and-bound: skip expensive collision search if even zero-shift score cannot beat bestFreeScore
                    double lowerBoundScore = (ratioError * 2.2) + (areaError * 1.1);
                    if (lowerBoundScore >= bestFreeScore)
                    {
                        continue;
                    }

                    int desiredCol = (int)Math.Round(centerCol - (c / 2.0));
                    int desiredRow = (int)Math.Round(centerRow - (r / 2.0));
                    GridRect desired = new GridRect { Col = desiredCol, Row = desiredRow, Cols = c, Rows = r };

                    GridRect freeSlot;
                    if (!FindNearestFreeSlot(desired, m, out freeSlot))
                    {
                        continue;
                    }

                    // Prevent automatic slideshow from teleporting the widget far away across the desktop
                    if (Math.Abs(freeSlot.Col - desiredCol) > 1 || Math.Abs(freeSlot.Row - desiredRow) > 1)
                    {
                        continue;
                    }

                    double shiftDist = Math.Sqrt(
                        Math.Pow(freeSlot.Col - desiredCol, 2) +
                        Math.Pow(freeSlot.Row - desiredRow, 2));

                    // Prioritize staying in place, aspect ratio fidelity, and visual area stability
                    double score = (ratioError * 2.2) + (areaError * 1.1) + (shiftDist * 2.5);
                    if (score < bestFreeScore)
                    {
                        bestFreeScore = score;
                        bestFree = freeSlot;
                        foundFree = true;
                    }
                }
            }

            if (foundFree)
            {
                return bestFree;
            }

            return FindBestFreeSlotWithShrink(current, m);
        }

        /// <summary>
        /// Scale grid size up or down by 1 step while preserving approximate aspect ratio
        /// and avoiding overlap with desktop icons.
        /// </summary>
        public static bool ScaleGridStep(GridRect current, int delta, double targetAspectRatio, DesktopGridMetrics m, out GridRect result)
        {
            int nextCols = current.Cols;
            int nextRows = current.Rows;

            if (delta > 0)
            {
                if (targetAspectRatio >= 1.0)
                {
                    nextCols++;
                    nextRows = Math.Max(1, (int)Math.Round((nextCols * m.CellWidth) / (targetAspectRatio * m.CellHeight)));
                }
                else
                {
                    nextRows++;
                    nextCols = Math.Max(1, (int)Math.Round((nextRows * m.CellHeight * targetAspectRatio) / m.CellWidth));
                }
            }
            else if (delta < 0)
            {
                if (targetAspectRatio >= 1.0)
                {
                    nextCols = Math.Max(1, nextCols - 1);
                    nextRows = Math.Max(1, (int)Math.Round((nextCols * m.CellWidth) / (targetAspectRatio * m.CellHeight)));
                }
                else
                {
                    nextRows = Math.Max(1, nextRows - 1);
                    nextCols = Math.Max(1, (int)Math.Round((nextRows * m.CellHeight * targetAspectRatio) / m.CellWidth));
                }
            }

            if (nextCols == current.Cols && nextRows == current.Rows)
            {
                if (delta > 0) nextCols++;
                else if (delta < 0 && nextCols > 1) nextCols--;
                else if (delta < 0 && nextRows > 1) nextRows--;
            }

            GridRect desired = ClampGridRect(new GridRect
            {
                Col = current.Col,
                Row = current.Row,
                Cols = nextCols,
                Rows = nextRows
            }, m);

            if (FindNearestFreeSlot(desired, m, out result))
            {
                return true;
            }

            result = current;
            return false;
        }
    }
}
