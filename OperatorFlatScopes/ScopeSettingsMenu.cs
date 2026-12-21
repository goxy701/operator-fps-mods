using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Michsky.MUIP;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace OperatorFlatScopes;

internal static class ScopeSettingsMenu
{
    private const string Label = "Magnified view";
    private const string ModelLabel = "Optic appearance";
    private const string HeldLabel = "Fade optics while held";
    private const string CoOpLabel = "Multiplayer optics";
    private const string OpacityLabel = "Optic body opacity (%)";
    private const string Section = "Clear Sights";
    private static readonly Dictionary<int, (CustomDropdown Clear, CustomDropdown Models, CustomDropdown Held, Slider Opacity, CustomDropdown CoOp)> controls = new();
    private static ConfigEntry<bool> enabled;
    private static ConfigEntry<SightModelAppearance> models;
    private static ConfigEntry<bool> fadeHeld;
    private static ConfigEntry<int> opacity;
    private static ConfigEntry<bool> privateCoop;
    private static ConfigEntry<bool> allLobbies;
    private static int MultiplayerChoice => allLobbies.Value ? 2 : privateCoop.Value ? 1 : 0;
    private static ManualLogSource log;
    private static bool applying;
    private static bool failed;

    internal static void Install(Harmony harmony, ConfigEntry<bool> setting, ConfigEntry<SightModelAppearance> appearance,
        ConfigEntry<bool> held, ConfigEntry<int> modelOpacity, ConfigEntry<bool> coOp, ConfigEntry<bool> multiplayer, ManualLogSource logger)
    {
        enabled = setting;
        models = appearance;
        fadeHeld = held;
        opacity = modelOpacity;
        privateCoop = coOp;
        allLobbies = multiplayer;
        log = logger;
        var method = AccessTools.Method(typeof(PlayMenu), nameof(PlayMenu.OpenSubmenu));
        if (method == null)
        {
            log.LogWarning("Player settings hook unavailable. The Flat Scopes config remains available.");
            return;
        }

        harmony.Patch(method, postfix: new HarmonyMethod(typeof(ScopeSettingsMenu), nameof(AddControl)));
        var makeRows = AccessTools.Method(typeof(PauseMenuScreen), "MakeRows");
        if (makeRows != null)
            harmony.Patch(makeRows, prefix: new HarmonyMethod(typeof(ScopeSettingsMenu), nameof(AddBeforePauseRows)));
    }

    private static void AddControl(PlayMenu __instance, string __0)
    {
        if (__0 != null && __0.StartsWith("Settings/", StringComparison.Ordinal))
            TryAdd(__instance);
    }

    private static void AddBeforePauseRows(PauseMenuScreen __instance, Transform __3)
    {
        // The visible pause page builds its rows from the old settings controls.
        if (__3 != null && (__3.name == "Settings/Player" || InPlayerTab(__3)) && __instance._menu != null)
        {
            TryAdd(__instance._menu);
            var order = PauseMenuScreen.SectionOrder;
            if (!order.Contains(Section))
                PauseMenuScreen.SectionOrder = order.Append(Section).ToArray();
            PauseMenuScreen.RowSections[Label] = Section;
            PauseMenuScreen.RowSections[ModelLabel] = Section;
            PauseMenuScreen.RowSections[HeldLabel] = Section;
            PauseMenuScreen.RowSections[CoOpLabel] = Section;
            PauseMenuScreen.RowSections[OpacityLabel] = Section;
            PauseMenuScreen.LabelNames[OpacityLabel] = OpacityLabel;
            PauseMenuScreen.RowHelp[Label] = "Choose the stock scope image or full-screen zoom for supported scopes.";
            PauseMenuScreen.RowHelp[ModelLabel] = "Translucent fades optic bodies and rear irons. Hidden removes rear irons and reflex housings while aiming. Use Stock if you need the rear aperture.";
            PauseMenuScreen.RowHelp[HeldLabel] = "Fades mounted optic bodies and supports while holding the weapon outside ADS.";
            PauseMenuScreen.RowHelp[CoOpLabel] = "Private co-op checks matching mods automatically. All lobbies includes public games. Confirm everyone uses the same mods yourself.";
            PauseMenuScreen.RowHelp[OpacityLabel] = "Sets the shared body opacity for held optics, translucent sights, magnifiers, and picture-in-picture housings.";
        }
    }

    private static void TryAdd(PlayMenu menu)
    {
        if (failed)
            return;

        int menuId = menu.GetInstanceID();
        if (controls.TryGetValue(menuId, out var existing) && existing.Clear != null && existing.Models != null &&
            existing.Held != null && existing.Opacity != null && existing.CoOp != null)
            return;

        CustomDropdown control = null;
        CustomDropdown modelControl = null;
        CustomDropdown heldControl = null;
        CustomDropdown coopControl = null;
        Slider opacityControl = null;
        try
        {
            CustomDropdown template = menu.healthUICharacterSettings;
            if (template == null || !InPlayerTab(template.transform))
                return;

            var adsRow = menu.AdsZoomEnable != null ? menu.AdsZoomEnable.transform.parent : null;
            control = AddDropdown(menu, template, Label, adsRow, enabled.Value ? 1 : 0, SetValue, "Picture-in-picture", "Full-screen zoom");
            modelControl = AddDropdown(menu, template, ModelLabel, FindRow(control, Label), (int)models.Value,
                SetModels, "Stock", "Translucent", "Hidden");
            heldControl = AddDropdown(menu, template, HeldLabel, FindRow(modelControl, ModelLabel), fadeHeld.Value ? 1 : 0,
                SetHeld, "Off", "On");
            opacityControl = AddOpacitySlider(FindRow(heldControl, HeldLabel));
            coopControl = AddDropdown(menu, template, CoOpLabel, FindRow(opacityControl, OpacityLabel), MultiplayerChoice,
                SetCoop, "Off", "Private co-op", "All lobbies");
            controls[menuId] = (control, modelControl, heldControl, opacityControl, coopControl);
            log.LogInfo("Clear Sights controls added to Player settings.");
        }
        catch (Exception error)
        {
            DestroyRow(control, Label);
            DestroyRow(modelControl, ModelLabel);
            DestroyRow(heldControl, HeldLabel);
            DestroyRow(coopControl, CoOpLabel);
            DestroyRow(opacityControl, OpacityLabel);
            failed = true;
            log.LogWarning($"Could not add the Clear Sights settings. {error.Message}");
        }
    }

    private static Slider AddOpacitySlider(Transform after)
    {
        var row = new GameObject(OpacityLabel, Il2CppType.Of<RectTransform>());
        row.transform.SetParent(after.parent, false);
        row.transform.SetSiblingIndex(after.GetSiblingIndex() + 1);
        var caption = new GameObject("Label", Il2CppType.Of<RectTransform>());
        caption.transform.SetParent(row.transform, false);
        var text = caption.AddComponent(Il2CppType.Of<TextMeshProUGUI>()).Cast<TextMeshProUGUI>();
        text.font = after.GetComponentInChildren<TMP_Text>(true)?.font;
        text.text = OpacityLabel;
        var control = row.AddComponent(Il2CppType.Of<Slider>()).Cast<Slider>();
        control.minValue = 1;
        control.maxValue = 100;
        control.wholeNumbers = true;
        control.SetValueWithoutNotify(opacity.Value);
        control.onValueChanged.AddListener(DelegateSupport.ConvertDelegate<UnityAction<float>>(SetOpacity));
        return control;
    }

    private static CustomDropdown AddDropdown(PlayMenu menu, CustomDropdown template, string label, Transform after,
        int selection, Action<int> changed, params string[] choices)
    {
        var control = menu.CreateSettingsDropdown(template, label, 1);
        var row = FindRow(control, label);
        if (row == null)
            throw new InvalidOperationException($"The {label} settings row is missing.");

        PlayMenu.ConfigureFrameGenerationDropdown(control, DelegateSupport.ConvertDelegate<UnityAction<int>>(changed));
        var labels = new Il2CppSystem.Collections.Generic.List<string>();
        foreach (string choice in choices)
            labels.Add(choice);
        PlayMenu.SetFrameGenerationDropdownOptions(control, labels, Math.Clamp(selection, 0, choices.Length - 1));
        if (after != null && after.parent == row.parent)
            row.SetSiblingIndex(after.GetSiblingIndex() + 1);
        row.gameObject.SetActive(true);
        var layout = row.GetComponent<LayoutElement>();
        if (layout != null)
            layout.ignoreLayout = false;
        var content = row.parent.GetComponent<RectTransform>();
        if (content != null)
            LayoutRebuilder.MarkLayoutForRebuild(content);
        return control;
    }

    private static bool InPlayerTab(Transform control)
    {
        for (Transform item = control.parent; item != null; item = item.parent)
            if (item.name == "Settings/Player")
                return true;
        return false;
    }

    private static void SetValue(int option)
    {
        if (applying || option is < 0 or > 1)
            return;

        enabled.Value = option == 1;
        SyncControls();
    }

    private static void SetModels(int option)
    {
        if (applying || option is < 0 or > 2)
            return;
        models.Value = (SightModelAppearance)option;
        SyncControls();
    }

    private static void SetHeld(int option)
    {
        if (applying || option is < 0 or > 1)
            return;
        fadeHeld.Value = option == 1;
        SyncControls();
    }

    private static void SetOpacity(float value)
    {
        opacity.Value = Mathf.RoundToInt(value);
        foreach (var rows in controls.Values)
            if (rows.Opacity != null)
                rows.Opacity.SetValueWithoutNotify(opacity.Value);
    }

    private static void SetCoop(int option)
    {
        if (applying || option is < 0 or > 2)
            return;
        privateCoop.Value = option == 1;
        allLobbies.Value = option == 2;
        SyncControls();
    }

    private static void SyncControls()
    {
        applying = true;
        try
        {
            foreach (var rows in controls.Values)
            {
                SyncDropdown(rows.Clear, enabled.Value ? 1 : 0);
                SyncDropdown(rows.Models, (int)models.Value);
                SyncDropdown(rows.Held, fadeHeld.Value ? 1 : 0);
                SyncDropdown(rows.CoOp, MultiplayerChoice);
            }
        }
        finally
        {
            applying = false;
        }
    }

    private static void SyncDropdown(CustomDropdown control, int option)
    {
        if (control != null && control.selectedItemIndex != option)
            control.SetDropdownIndex(option);
    }

    internal static void Remove()
    {
        foreach (var rows in controls.Values)
        {
            DestroyRow(rows.Clear, Label);
            DestroyRow(rows.Models, ModelLabel);
            DestroyRow(rows.Held, HeldLabel);
            DestroyRow(rows.Opacity, OpacityLabel);
            DestroyRow(rows.CoOp, CoOpLabel);
        }
        controls.Clear();
    }

    private static void DestroyRow(Component control, string label)
    {
        var row = FindRow(control, label);
        if (row != null)
            Object.Destroy(row.gameObject);
    }

    private static Transform FindRow(Component control, string label)
    {
        for (Transform item = control != null ? control.transform : null; item != null; item = item.parent)
            if (item.name == label)
                return item;
        return null;
    }
}
