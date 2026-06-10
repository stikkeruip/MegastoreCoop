using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using MegastoreCoop.Net.Economy;

namespace MegastoreCoop.Game.Economy
{
    /// <summary>
    /// The real money seam — the only Economy code that names EconomyManager / EventManager.
    ///
    /// Verified against Assembly-CSharp: money runs through a string-keyed event bus. Callers raise
    /// EventManager.NotifyEvent&lt;float&gt;(key, amount); EconomyManager.AddSoftCurrency/RemoveSoftCurrency
    /// are SUBSCRIBERS (where the value changes) and SoftCurrencyDisplay is another subscriber (where the
    /// HUD repaints). So the mirror RAISES the event rather than calling the method directly — that way
    /// the on-screen number (and its +/- highlight) updates exactly as in single-player. Calling the
    /// method directly is what made the balance change invisibly until a scene reload.
    /// </summary>
    public sealed class EconomyBridge : IEconomyBridge
    {
        private const float Epsilon = 0.005f;   // ignore sub-cent deltas so a no-op mirror never flashes "+$0"

        // EventManager.NotifyEvent<float>(string key, float amount), resolved once.
        private static readonly MethodInfo NotifyFloat = ResolveNotifyFloat();

        private static MethodInfo ResolveNotifyFloat()
        {
            Type t = AccessTools.TypeByName("EventManager");
            MethodInfo def = t?.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                .FirstOrDefault(m => m.Name == "NotifyEvent"
                                     && m.IsGenericMethodDefinition
                                     && m.GetGenericArguments().Length == 1
                                     && m.GetParameters().Length == 2);
            return def?.MakeGenericMethod(typeof(float));
        }

        public float ReadBalance()
            => EconomyManager.Instance != null ? EconomyManager.Instance.SoftCurrency : 0f;

        public void ApplyDelta(float delta)
        {
            if (EconomyManager.Instance == null) return;          // no economy yet (menu/loading)
            if (delta < Epsilon && delta > -Epsilon) return;      // nothing meaningful to apply

            string key = delta > 0f ? EconomyEvents.ADD_SOFT_CURRENCY : EconomyEvents.REMOVE_SOFT_CURRENCY;
            float amount = delta > 0f ? delta : -delta;

            // Guard so our own Add/RemoveSoftCurrency prefix recognises this as the authoritative
            // apply / mirror it is — run the real handler, don't bounce it back as an intent.
            MoneyPatches.ApplyingRemote = true;
            try
            {
                if (NotifyFloat != null)
                {
                    NotifyFloat.Invoke(null, new object[] { key, amount });   // value changes AND HUD repaints
                }
                else
                {
                    // Fallback if the bus can't be resolved: keep the value correct (HUD lags till a repaint).
                    if (delta > 0f) EconomyManager.Instance.AddSoftCurrency(amount);
                    else EconomyManager.Instance.RemoveSoftCurrency(amount);
                }
            }
            finally { MoneyPatches.ApplyingRemote = false; }
        }
    }
}
