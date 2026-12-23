using System.Collections.Generic;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Fits a square sail's brace orders to its own swing. An order names a position (both sheets 0.5 is Ahead, 0 and 1
    /// full port), and a yard that turns further one way than the other is not square to the hull with its sheets at
    /// half. Orders are kept and saved as positions; this turns them into sheet lengths when they are carried out.
    /// </summary>
    public static class SquareBrace
    {
        /// <summary>The sheet lengths that put this sail at an ordered position. A jib's order is already its lengths.</summary>
        public static void Fit(DualSheetSail sail, float port, float starboard, out float portLength, out float starboardLength)
        {
            portLength = port;
            starboardLength = starboard;
            if (!TrySwing(sail, out float min, out float max))
                return;
            portLength = SailPictures.PortLength(port, min, max);
            starboardLength = SailPictures.StarboardLength(starboard, min, max);
        }

        /// <summary>The winch targets, port then starboard, for an ordered position.</summary>
        public static WinchTarget[] Targets(DualSheetSail sail, float port, float starboard)
        {
            Fit(sail, port, starboard, out float portLength, out float starboardLength);
            return new[]
            {
                new WinchTarget(sail.getPortSheetWinch(), portLength),
                new WinchTarget(sail.getStarboardSheetWinch(), starboardLength),
            };
        }

        /// <summary>The position these sheet lengths hold the sail at: <see cref="Fit"/> the other way.</summary>
        public static void Position(DualSheetSail sail, ref float port, ref float starboard)
        {
            if (!TrySwing(sail, out float min, out float max))
                return;
            port = SailPictures.PortPosition(port, min, max);
            starboard = SailPictures.StarboardPosition(starboard, min, max);
        }

        /// <summary>The widest swing among these sails' yards; false when none is a square sail.</summary>
        public static bool TryWidestSwing(IEnumerable<ICommonSailActions> sails, out float min, out float max)
        {
            min = max = 0f;
            bool found = false;
            foreach (var sail in sails)
            {
                if (!TrySwing(sail as DualSheetSail, out float a, out float b) || found && Mathf.Abs(b - a) <= Mathf.Abs(max - min))
                    continue;
                min = a;
                max = b;
                found = true;
            }
            return found;
        }

        /// <summary>
        /// How far a square sail's yard swings, in degrees clockwise from above: where the port sheet hauled in puts it,
        /// and where the starboard one does. The limits come from what it would foul on its mast, so they differ from
        /// mast to mast and side to side.
        /// </summary>
        public static bool TrySwing(DualSheetSail sail, out float min, out float max)
        {
            min = max = 0f;
            if (sail == null || sail.getSubtype() != DualSheetSail.DualSheetSailSubtype.Square || !sail.getRealSail())
                return false;
            // A topsail turns with the sail below, whose sheets it shares and whose limits those sheets run between.
            var winch = sail.getPortSheetWinch();
            var rope = winch ? winch.rope as RopeControllerSailAngleSquare : null;
            var turned = rope && rope.squareAngleMaster ? rope.squareAngleMaster.GetComponent<Sail>() : null;
            if (!turned) turned = sail.getRealSail();
            min = turned.minAngle;
            max = turned.maxAngle;
            var hinge = turned.GetComponent<HingeJoint>();
            if (hinge && turned.shipRigidbody
                && Vector3.Dot(turned.transform.TransformDirection(hinge.axis), turned.shipRigidbody.transform.up) < 0f)
            {
                min = -min;
                max = -max;
            }
            return true;
        }
    }
}
