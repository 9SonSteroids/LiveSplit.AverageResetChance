using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using System.Xml;
using LiveSplit.Model;
using LiveSplit.UI;
using LiveSplit.UI.Components;

namespace LiveSplit.AverageResetChance
{
    /// <summary>
    /// Transparent proxy wrapping an existing LiveSplit IComponent so inline reset %
    /// augmentation runs right after InnerComponent.Update(...) regardless of layout order.
    /// </summary>
    public sealed class AugmentingComponentProxy : IComponent
    {
        private readonly IComponent _inner;
        private readonly AverageDisplayAugmenter _augmenter;
        private readonly bool _isSplitsLike;
        private readonly Func<int> _getSettingsHashCodeDelegate;

        public IComponent InnerComponent
        {
            get { return _inner; }
        }

        internal AverageDisplayAugmenter Augmenter
        {
            get { return _augmenter; }
        }

        public string ComponentName
        {
            get { return _inner.ComponentName; }
        }

        public float HorizontalWidth
        {
            get { return _inner.HorizontalWidth; }
        }

        public float MinimumHeight
        {
            get { return _inner.MinimumHeight; }
        }

        public float VerticalHeight
        {
            get { return _inner.VerticalHeight; }
        }

        public float MinimumWidth
        {
            get { return _inner.MinimumWidth; }
        }

        public float PaddingTop
        {
            get { return _inner.PaddingTop; }
        }

        public float PaddingBottom
        {
            get { return _inner.PaddingBottom; }
        }

        public float PaddingLeft
        {
            get { return _inner.PaddingLeft; }
        }

        public float PaddingRight
        {
            get { return _inner.PaddingRight; }
        }

        public IDictionary<string, Action> ContextMenuControls
        {
            get { return _inner.ContextMenuControls; }
        }

        public AugmentingComponentProxy(IComponent inner, AverageDisplayAugmenter augmenter)
        {
            if (inner == null)
                throw new ArgumentNullException("inner");
            if (augmenter == null)
                throw new ArgumentNullException("augmenter");

            _inner = inner;
            _augmenter = augmenter;
            _isSplitsLike = augmenter.IsSplitsLikeComponent(inner);

            MethodInfo mi = inner.GetType().GetMethod("GetSettingsHashCode", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
            if (mi != null && mi.ReturnType == typeof(int))
            {
                try
                {
                    _getSettingsHashCodeDelegate = (Func<int>)Delegate.CreateDelegate(typeof(Func<int>), inner, mi);
                }
                catch
                {
                    _getSettingsHashCodeDelegate = null;
                }
            }
        }

        public void DrawHorizontal(Graphics g, LiveSplitState state, float height, Region clipRegion)
        {
            _inner.DrawHorizontal(g, state, height, clipRegion);
        }

        public void DrawVertical(Graphics g, LiveSplitState state, float width, Region clipRegion)
        {
            if (_isSplitsLike)
            {
                AverageDisplayAugmenter.SplitsDrawContext ctx = _augmenter.BeginSplitsVerticalDraw(_inner, state, g, width, clipRegion);
                try
                {
                    _inner.DrawVertical(g, state, width, clipRegion);
                    if (ctx != null)
                        _augmenter.EndSplitsVerticalDraw(ctx, g, state, width, clipRegion);
                }
                finally
                {
                    if (ctx != null)
                        AverageDisplayAugmenter.RestoreSplitsDrawContext(ctx);
                }
            }
            else
            {
                _inner.DrawVertical(g, state, width, clipRegion);
            }
        }

        public Control GetSettingsControl(LayoutMode mode)
        {
            return _inner.GetSettingsControl(mode);
        }

        public XmlNode GetSettings(XmlDocument document)
        {
            return _inner.GetSettings(document);
        }

        public int GetSettingsHashCode()
        {
            if (_getSettingsHashCodeDelegate != null)
                return _getSettingsHashCodeDelegate();

            XmlDocument doc = new XmlDocument();
            XmlNode node = _inner.GetSettings(doc);
            return (node != null && node.InnerXml != null) ? node.InnerXml.GetHashCode() : 0;
        }

        public void SetSettings(XmlNode settings)
        {
            _inner.SetSettings(settings);
        }

        public void Update(IInvalidator invalidator, LiveSplitState state, float width, float height, LayoutMode mode)
        {
            _inner.Update(invalidator, state, width, height, mode);
            bool changed = _augmenter.AugmentComponent(_inner, state);
            if (changed && invalidator != null)
            {
                invalidator.Invalidate(0, 0, width, height);
            }
        }

        public void Dispose()
        {
            _inner.Dispose();
        }
    }
}
