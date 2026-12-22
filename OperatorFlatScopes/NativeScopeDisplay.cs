using AttachmentSystem.Weapons;

namespace OperatorFlatScopes;

// A clip-on can borrow the day scope's specification and live on a separate mount.
// Inspect the complete local weapon once per rebuild, even when its lens is inactive.
internal static class NativeScopeDisplay
{
    private static WeaponBase inspected;
    private static bool preserve;

    internal static void Invalidate(WeaponAttachmentRoot __instance)
    {
        if (inspected != null && __instance.transform.IsChildOf(inspected.transform))
            inspected = null;
    }

    internal static bool Required(WeaponBase weapon, ADS sight)
    {
        if (weapon == null || sight?.ClipOn != null)
            return true;
        if (weapon != inspected)
        {
            preserve = HasSpecialOptic(weapon);
            inspected = weapon;
        }
        return preserve;
    }

    private static bool HasSpecialOptic(WeaponBase weapon)
    {
        // The PVS-30 (1159) has no specification until the game links it to a day optic.
        // The REAP-IR (1183) also needs its own display during that initial setup.
        foreach (var part in weapon.GetComponentsInChildren<WeaponAttachment>(true))
            if (part != null && part.Category == AttachmentCategory.Scope &&
                (part.CatalogId is 1159 or 1183 || ScopeProjection.UsesStockDisplay(part.name)))
                return true;
        foreach (var optic in weapon.GetComponentsInChildren<AttachmentOptic>(true))
            if (optic != null && (optic.IsNVGOptic || optic.NvgScopeController != null ||
                ScopeProjection.UsesStockDisplay(optic.name)))
                return true;
        foreach (var scope in weapon.GetComponentsInChildren<UltimateScopes.ScopeController>(true))
            if (scope != null && (ScopeProjection.UsesStockDisplay(scope.name) ||
                (scope.ScopeSpecification is { } spec && ScopeProjection.UsesStockDisplay(spec.name))))
                return true;
        return false;
    }
}
