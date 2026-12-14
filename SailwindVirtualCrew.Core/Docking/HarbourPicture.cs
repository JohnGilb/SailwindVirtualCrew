using System;

namespace SailwindVirtualCrew.Core.Docking
{
    /// <summary>What lies at a spot of a harbour, as the planner sees it for one ship. Later ones hide earlier ones.</summary>
    public enum HarbourGround : byte
    {
        Open,
        /// <summary>Deep enough, but another vessel lies there.</summary>
        Vessel,
        /// <summary>Under water at the level planned for, but too shallow for her.</summary>
        Shallow,
        /// <summary>Dry land or the town.</summary>
        Land,
    }

    /// <summary>
    /// A harbour as the docking planner sees it, as a picture for the docking chart: which spots are blocked, and by what.
    /// Positions are metres from the island; rows run from the south.
    /// </summary>
    public sealed class HarbourPicture
    {
        /// <summary>The south-west corner, and the metres a cell is wide.</summary>
        public readonly float X0, Z0, Cell;
        public readonly int Width, Height;
        public readonly HarbourGround[] Cells;

        public HarbourPicture(float x0, float z0, float cell, int width, int height)
        {
            X0 = x0;
            Z0 = z0;
            Cell = cell;
            Width = width;
            Height = height;
            Cells = new HarbourGround[width * height];
        }

        /// <summary>What lies at a spot; open sea outside the picture.</summary>
        public HarbourGround At(float x, float z)
        {
            int i = (int)Math.Floor((x - X0) / Cell), j = (int)Math.Floor((z - Z0) / Cell);
            return i < 0 || j < 0 || i >= Width || j >= Height ? HarbourGround.Open : Cells[j * Width + i];
        }
    }
}
