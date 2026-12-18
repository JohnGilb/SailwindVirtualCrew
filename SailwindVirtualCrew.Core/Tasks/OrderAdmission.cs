using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>What <see cref="TaskBoard.Admit"/> decided for an order.</summary>
    public sealed class OrderAdmission
    {
        public bool Accepted { get; private set; }
        /// <summary>Why it was refused (null when accepted).</summary>
        public string Reason { get; private set; }
        /// <summary>The higher-ranked order that refused it; null when a control hold did.</summary>
        public CrewTask RefusedBy { get; private set; }
        /// <summary>Orders on the same dimensions it replaces (cancelled by <see cref="TaskBoard.SubmitOrder"/>).</summary>
        public IReadOnlyList<CrewTask> Replaced { get; private set; } = Array.Empty<CrewTask>();
        /// <summary>Orders on the same dimensions that cannot be replaced just now: it waits behind them.</summary>
        public IReadOnlyList<CrewTask> WaitsBehind { get; private set; } = Array.Empty<CrewTask>();

        internal static OrderAdmission Accept(List<CrewTask> replaced, List<CrewTask> waitsBehind) =>
            new OrderAdmission { Accepted = true, Replaced = replaced, WaitsBehind = waitsBehind };

        internal static OrderAdmission Refuse(CrewTask by, string reason) =>
            new OrderAdmission { Accepted = false, RefusedBy = by, Reason = reason };
    }
}
