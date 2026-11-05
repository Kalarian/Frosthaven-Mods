using System;
using HarmonyLib;
using I2.Loc;
using TMPro;
using UnityEngine;
using UnityEngine.Events;

namespace FrosthavenMods
{
    /// <summary>
    /// Our yes/no boxes (GameState.ShowGenericConfirmButton, asked through GHPlague.Ask) name their buttons with our own
    /// FHMODS_* terms. The confirmation box puts button terms straight into I2 Localize components (Localize.SetTerm),
    /// which never go through GLOOM.LocalizationManager, where our terms are answered: a term I2 doesn't know leaves the
    /// prefab's text, so the buttons read CONFIRM / CANCEL (bench 2026-11-05: the Tireless Retribution box). After the
    /// box is set up, a button whose term is one of ours gets our text written into its label. The box resets its terms
    /// to GUI_CONFIRM / GUI_CANCEL each time it opens (ResetConfirmationBox), so the game's own boxes are untouched.
    /// Display only: the answer still travels through the game's own synced confirmation.
    /// </summary>
    [HarmonyPatch]
    internal static class ConfirmButtons
    {
        [HarmonyPatch(typeof(UIConfirmationBoxManager), nameof(UIConfirmationBoxManager.ShowGenericConfirmation),
            new[] { typeof(string), typeof(string), typeof(UnityAction), typeof(UnityAction), typeof(string), typeof(string), typeof(Color?), typeof(bool), typeof(bool), typeof(UIConfirmationBoxManager.CheckboxParams) })]
        [HarmonyPostfix]
        private static void OurButtonTexts(string confirmButtonKey, string cancelButtonKey, Localize ___confirmButtonText, Localize ___cancelButtonText)
        {
            Label(___confirmButtonText, confirmButtonKey);
            Label(___cancelButtonText, cancelButtonKey);
        }

        private static void Label(Localize button, string key)
        {
            if (button == null || key == null || !key.StartsWith("FHMODS_", StringComparison.Ordinal)) return;
            try
            {
                string text = GLOOM.LocalizationManager.GetTranslation(key, skipWarnings: true);
                if (string.IsNullOrEmpty(text) || text == key) return;
                TMP_Text label = button.GetComponent<TMP_Text>() ?? button.GetComponentInChildren<TMP_Text>(true);
                if (label != null) label.text = text;
            }
            catch (Exception e) { Plugin.Log.LogWarning($"Confirmation box: could not label the '{key}' button: {e.Message}"); }
        }
    }
}
