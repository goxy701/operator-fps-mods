# Clear Sights for OPERATOR

In OPERATOR, open **Settings → Player → Clear Sights** to switch between full-screen magnified view and PiP. The setting takes effect on the next scoped frame and saves to the mod's config.

**Settings → Player → Clear Sights** groups magnified view, ADS appearance, held fade, shared opacity, and multiplayer optics.

- **Stock** uses the original game appearance while aiming.
- **Translucent** applies the slider to the selected sight and dedicated supports, folded magnifiers, and picture-in-picture scope casings. The slider defaults to **60% opacity**.
- **Hidden** removes the unmagnified sight model when it has a native reflex reticle. The shared slider still sets the opacity of folded magnifiers, picture-in-picture housings, and upper sights that rely on physical aiming references.

Detachable rear irons follow the same controls. **Hidden** removes the rear iron while aiming, including when you have no other sight. Use **Translucent** or **Stock** if you need its aperture. Held fade uses the shared slider. Front posts, receiver rails, launcher sights and weapon-integrated geometry keep their stock appearance. The catalog check for build 27546200 covered 30 rear attachments with 86 model renderers.

**Fade optics while held** applies the same slider to optic bodies, attached upper sights, dedicated supports, and their physical glass. The default is **Off**. It works with all three ADS appearances. The idle scope projection is suppressed while the corresponding scope image is inactive, clearing the black disk inside a faded casing. Active lens images and native reticles keep their original materials. During a weapon switch, the game uses its regular holster and equip presentation.

Both custom ADS modes clear the tinted window drawn by the native holographic reticle shader in daylight and suppress inactive scope projections while aiming, including the dark disk below an upper sight or the rectangular image on a folded magnifier. In picture-in-picture, the opacity applies to the casing, attached upper sights, and the magnifier’s dedicated arms, mounts, and accessories. The game renders the active scope image and reticle normally. When an NVG lens is active, transparent bodies draw before the lens samples the scene. AK and SVD structural optic mounts retain their stock materials.

The sight models switch to the held appearance on the first frame out of ADS. Hidden mode keeps its model appearance through the game's holster and equip animations. Hidden and Translucent suppress the moving reticle during weapon switches and the aim-out blend. A plain stock reflex or PiP image remains under the game’s control. Full-screen magnifier zoom requires the flip to settle, the ADS blend to reach 80%, and the eye to line up with the front sight. Zoom ends as soon as the magnifier swings away. The folded reflex appears as soon as the eye lines up with the window. Its reticle stays visible through a flip until the full-screen image takes over. The supported magnifier housing animates without the PiP image or black lens projection during the handoff. Full-screen zoom also ends when the weapon leaves ADS or starts a switch. The relay reticle keeps its normal scale through brief interruptions to ADS while its position and rotation follow the sight. At 4× and above, the rendered view follows an off-center reticle only near the edge while the optic is in its normal aiming pose.

Unofficial graphics mod. The main camera renders the magnified world through a view originating just behind the optic’s rear lens. The game’s live magnification drives variable and toggle zoom. The overlay uses the optic’s own reticle artwork and projects its aim and roll into the magnified view. At low power, variable reticles fit within the projected width of the weapon and trim lower markings where they would cross the barrel or receiver. They blend to the compact full-power size as zoom increases. The apparent spacing of the markings against the scene varies with zoom. Magnifier reticles use the original front sight artwork and current brightness. The overlay has no aperture mask. The sight uses stock rendering if its reticle cannot be drawn. The rifle stays in the scene while the mod hides the selected optic and associated glass during the scoped render. Reloads and large aim offsets cancel the full-screen view. The front sight’s selected brightness step drives both overlay sizes. The full-screen relay samples the emitter hue from the front artwork. Increasing the brightness raises the opacity and brightens the core toward white. Zero emission stays off. This SDR approximation cannot reproduce the exact native HDR bloom.

The main camera starts from the game’s current ADS FOV. Full-screen prisms and LPVOs wait for 80% ADS and lens alignment. Once acquired, a wider alignment tolerance accommodates small movements. At 1× the FOV stays the same. Above 1×, the entire world view magnifies by the selected ratio. This removes the second scene camera and its independent frame limiter while aiming. The view uses the game camera’s rotation, so moving the weapon relative to the camera moves the reticle. The game’s camera transform and aiming inputs remain under game control. A sharp outside view at standard ADS zoom and a sharper magnified view inside the lens would require separate scene views.

Unsupported digital scopes retain their stock view. See Special optics below for the REAP-IR and PVS-30. With a folded magnifier, the game draws the enabled front reticle at its own size. Clear Sights handles the flip transition and full-screen magnification. It scales the EXPS-3, HS510c and OKP7 artwork using the current field of view and optical power, independent of how close the animated rifle comes to the camera. Other artwork uses a fallback size in the overlay. Matching the original shader bloom, eye relief or exact reticle size for every optic is not guaranteed. With head-mounted night vision, Clear Sights uses the selected body appearance while the game draws the NVG reticle and the PiP image. The game still controls scope magnification, sensitivity, inputs and zeroing. The mod addresses the cost of rendering an optic, independent of first-visit map stalls.

## Multiplayer optics

Open **Settings → Player → Clear Sights → Multiplayer optics**. Lone Wolf works in every mode.

- **Off** keeps the game's optics in multiplayer. This is the default on a fresh install.
- **Private co-op** retains the previous opt-in behavior. In private or friends-only PvE, the host and all players must select this mode and have matching BepInEx plugin files. This mode compares plugin hashes via Steam lobby metadata.
- **All lobbies** allows local rendering as host or guest in public and private Steam lobbies. You must check that everyone uses the same mods yourself, including after new players join. This mode does not advertise a plugin list or verify other players automatically.

The [OPERATOR Mod Policy](https://vectorinteractive.com/operator/mod-policy/) applies to multiplayer. The mod leaves the game's connection rules and modded-client identification intact.

## Special optics

Use the existing full-screen setting to enlarge the live REAP-IR or PVS-30 lens after aiming settles. The game still renders the sensor camera and its reticle and controls optical zoom. Filling a widescreen display crops the outer lens and costs more than ordinary single-camera zoom. Switch back to PiP for the complete lens. Head-mounted goggles keep their normal view.

Housing opacity and held fade still apply to the casings. The performance plugin leaves the sensor render target at native resolution.
