using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using NCalc;
using NCalc.Domain;
using Pulsar4X.Components;
using Pulsar4X.Engine;

namespace Pulsar4X.Interfaces
{
    public interface IComponentDesignAttribute
    {
        //void OnComponentInstantiation(Entity component);
        void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance);
        /// <summary>Runs while the part is still listed in <c>ComponentInstancesDB</c>: undo what this part itself added.</summary>
        void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance);
        /// <summary>Runs once the part is off the list: recalculate here what is summed from the parts that are left.</summary>
        void OnComponentRemoved(Entity parentEntity, ComponentInstance componentInstance) { }

        string AtbName();

        string AtbDescription();
    }
}