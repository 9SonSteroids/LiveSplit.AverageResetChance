using System;
using System.Reflection;
using LiveSplit.AverageResetChance;
using LiveSplit.Model;
using LiveSplit.UI.Components;

[assembly: ComponentFactory(typeof(AverageResetChanceFactory))]

namespace LiveSplit.AverageResetChance
{
    public class AverageResetChanceFactory : IComponentFactory
    {
        public string ComponentName
        {
            get { return "Average Reset Chance"; }
        }

        public string Description
        {
            get
            {
                return "Shows whole-run and per-segment reset chances for the Average Segments comparison, and displays reset chance % everywhere averages appear in LiveSplit.";
            }
        }

        public ComponentCategory Category
        {
            get { return ComponentCategory.Information; }
        }

        public IComponent Create(LiveSplitState state)
        {
            return new AverageResetChanceComponent(state);
        }

        public string UpdateName
        {
            get { return ComponentName; }
        }

        public string UpdateURL
        {
            get { return string.Empty; }
        }

        public string XMLURL
        {
            get { return string.Empty; }
        }

        public Version Version
        {
            get { return Assembly.GetExecutingAssembly().GetName().Version; }
        }
    }
}
