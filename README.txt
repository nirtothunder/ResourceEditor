Resource Editor (C# / WPF / .NET 10) - port of the DAVA Engine ResourceEditor

Run: open ResourceEditor.sln in Visual Studio 2026 -> F5. No external packages are needed.
(App.xaml uses ThemeMode="Dark" - requires .NET 9+.)

BUILD 11 (latest) - what changed
 - Export to Unity (.anim): new "Axis conversion into Unity" selector (mirror X / mirror Z / rotate 180 degrees about Y / none).
   Unity converts the right-handed FBX into its left-handed space when it imports the FBX; the .anim curves have to be converted the
   same way or the animation looks rotated, mirrored or scrambled. Which of these Unity uses for this FBX could not be verified here,
   so try the options in order (mirror X first). Use the same Scale in the FBX export and in this dialog. The curves are built from
   the same scale-free skeleton as the FBX, so "Convert Units" on or off does not matter for the animation; it only changes the
   size of the imported model.
 - The animations embedded in the FBX (one take per clip) go through Unity's own converter and need no axis option at all:
   Import the FBX, set Rig > Animation Type = Generic, open the Animation tab and the clips are listed.

BUILD 10 - what changed
 - Direct3D renderer: fixed the "everything is black / normals inverted / does not react to light" bug. The normal was flipped
   using the triangle winding, and these meshes have the opposite winding, so EVERY normal was flipped. Shading is now two-sided
   by the view direction and no longer depends on the winding.
 - New Settings > Graphics > "PBR debug view": shows one channel only (base color, normals, roughness, metallic, occlusion,
   emissive, shadow) so you can check each texture. The status line shows how many draws have BC / NM / RM / MISC textures.
 - Fixes for the Vortice 3.x API in ResourceEditor.D3D (unsigned sizes, ComparisonFunc, ambiguous MapFlags).
 - Texture choice (WPF view and everything that picks a "base color"): exact slot names first (baseColorMap, albedo, ...), and
   lightmap / normal / misc / roughness-metallic / mask slots are never used as the base color any more.
 - FBX: UnitScaleFactor is now 100 / Scale (the scene is in meters). With Scale = 1 keep "Convert Units" ON in the Unity importer;
   before the file said "centimeters", so Unity shrank the skeleton by 0.01 while the animation curves stayed in meters.
   For animation in Unity prefer the clips embedded in the FBX (Rig = Generic, the Animation tab lists one clip per take).
 - Not implemented yet: baked lightmaps (the lightmap / pbrLightmap slots use a second UV set and are ignored for now).

BUILD 9 - what changed - DIRECT3D RENDERER (experimental)
 - New optional project ResourceEditor.D3D (folder ResourceEditor.D3D): a Direct3D 11 renderer with
   * PBR shading following the game's shader (GGX, Smith, Schlick Fresnel; textures BC / NM / RM / MISC with the same channel
     packing; material properties baseColorFactor, roughnessMetallicFactor, emissiveColor, normalScale, uv transform),
   * sun shadows (shadow map with PCF), alpha test and alpha blending (sorted back to front),
   * MSAA 2x / 4x / 8x, anisotropic filtering, exponential fog, texture size reduction, tone mapping,
   * scene lights (directional, point, spot, ambient / sky) in Lit mode, otherwise a default sun and sky.
   The 3D view image comes from this renderer; icons, gizmos, selection boxes and the grid stay on top as before.
   Picking uses CPU ray casting. Skinned animation, solo clones, LODs and baked animation work as before.
 - HOW TO USE: open ResourceEditor.D3D.sln in Visual Studio 2026 and build both projects (Release). The renderer project copies
   ResourceEditor.D3D.dll and the Vortice libraries into the editor's output folder, sub-folder "gpu". Then in the editor open
   Tools > Settings > Graphics and tick "Use the Direct3D renderer". If the DLL is missing or Direct3D cannot start, the editor
   says so in the status bar and keeps the old WPF view. The normal ResourceEditor.sln does NOT include the renderer, so a problem
   in it can never stop the editor from building.
 - Settings > Graphics: anti-aliasing, shadow quality (off ... 8192), model quality (low = base color only, medium = PBR,
   high = PBR with normal maps), texture quality (quarter / half / full), anisotropic filtering, fog quality, LOD transition
   (picks the LOD by view distance; works in both renderers). Tank / water / effects quality and tank suspension are saved
   but not used yet (the viewer has no water, effects or suspension).
 - This renderer could not be compiled or run where it was written (no .NET SDK or GPU there). The Vortice API calls were written
   from memory, so expect to send me compiler errors for ResourceEditor.D3D on the first build; the editor project is unaffected.

BUILD 8 - what changed
 - Material editor rebuilt around the REAL material definitions of the game. The definitions were extracted from the shaders you
   sent (Materials.zip): 60 material templates, 408 shader properties and 149 texture slots with their descriptions and their
   activation conditions (#if). The editor now shows, for the selected material:
   * Material (fxName): a list of all templates (PBR, PBRLandscape, PBRSpeedTree, ...) to choose from.
   * Options (flags): the presets of the template as check boxes (alpha test, alpha blend, vertex color, ...), plus raw flags.
   * Textures: EVERY slot the shader uses with its current options (for PBR: baseColorMap, baseNormalMap, baseRMMap, miscMap,
     maskMap, ...), with a description, a thumbnail, the path box, a Browse button, "no texture" and "use inherited" buttons.
     Inherited textures (from the parent material) are shown and can be overridden. Slots that are disabled by the current
     options can be shown with a check box.
   * Properties: EVERY shader property that is active with its default value (for PBR: baseColorFactor, roughnessMetallicFactor,
     emissiveColor, normalScale, uv transform, ...), editable as numbers; colors get a swatch + "Pick..." color picker.
     Bold = set on this material, normal = inherited, dim = shader default; the arrow button removes the override.
 - Still missing: PBR shading in the 3D view. The WPF 3D view cannot do per-pixel PBR, normal maps or shadows; that needs the
   Direct3D renderer (next step). Material values you edit are saved correctly into the scene.

BUILD 7 - what changed
 - Material editor (right panel, tab Materials; also Tools > Material Editor): pick any material of the scene (the ones used
   by the selected object are listed first, marked with *). Edit name, shader (fxName), quality group, parent material,
   flags (add / change / remove), texture slots (path, Browse button, thumbnail, add / remove slots, inherited slots shown
   read-only) and properties (float, vec2, vec3, vec4; colors have a swatch + "Pick..." button; add / remove properties).
   Property values use the engine's blob layout [type][count][floats]. All edits are undoable and are saved with the scene
   (File > Save Scene / Export Scene), and the 3D view updates immediately.
 - Color picker like in other applications (saturation/value square, hue slider, RGB, hex, old/new preview): used for light
   colors (click the swatch or "Pick...") and for color properties of materials (with alpha for vec4 colors).

BUILD 6 - what changed
 - Unity .anim export is now built from the SAME scale-free skeleton as the FBX export (same bones, same scale, same axes),
   so it matches the FBX you imported into Unity. Before, the clip was computed from the original chain (root scale 0.01,
   centimeters), which made the animation "far away" compared with the FBX bones. In the Export-to-Unity dialog set the
   same Scale as in the FBX export.
 - .anim file size: keys are reduced (Douglas-Peucker, error below 0.1 mm / 0.01 degree), constant curves get one key, scale
   curves are no longer written, and every key takes one line instead of eleven. Typical files shrink from tens of MB to a
   few MB. Untick "Reduce keys" for a key-per-frame export.
 - FBX: mirrored bones (negative scale, e.g. symmetric pistons) keep their mirroring. They used to lose it, which sent such
   parts away from the model. The common uniform scale of a joint chain is now removed using the cube root of the
   determinant instead of per-row normalization.

BUILD 5 - what changed
 - FBX: fixed twisted / distorted skinned meshes. These skeletons carry a 0.01 (cm -> m) scale in the root joint, and that
   scale ended up in the bind pose of every bone; Blender and Unity cannot keep scale in a rest pose, so the bones and the
   mesh no longer matched (while the animation still looked right). The skeleton is now exported without scale, in meters,
   with the animation baked from the same scale-free chain. The skinning result is mathematically the same as the engine's
   (checked on raven, pig and altar book: max difference 0.6 mm / 3 mm / 0.00004 mm). Scale animation of bones is not
   written to the FBX (only translation and rotation), which is where the few millimeters of difference come from.

BUILD 4 - what changed
 - File > Export FBX (no materials)...: binary FBX 7.4 with meshes, normals and UVs, no materials or textures.
   Options: scale, up axis (Y-up or Z-up), vehicle origins, skeleton + skin weights, animations (one take per clip).
   * Vehicle origins follow the rules of the Blender add-on: hull origin = bottom center of the hull bounding box,
     hull_* parts use the hull origin, turrets use the positions from the vehicle XML (turretPositions) or the lowest
     point of the turret, guns use the back (lowest 15% in Y) of the gun, gun masks follow their gun, wheels use their center.
   * Skinned models are exported with the joint hierarchy (LimbNodes), skin clusters and baked animation curves
     (translation / rotation / scale per joint), so the animation lives inside the FBX and Unity does not need
     separate .anim files or matching bone paths.
   * The FBX writer was checked by writing and reading back the binary structure; it could not be opened in Blender / Unity
     here, so please report anything an importer complains about.

BUILD 3 - what changed
 - Move / rotate / scale objects like in Blender 3.6: select an object and press G (move), R (rotate) or S (scale);
   X / Y / Z limits the change to a world axis, Shift+X / Y / Z to a plane, type a number for an exact value
   (G X 5 Enter), Enter or left click applies, Esc or right click cancels. Or use the toolbar tools (Move / Rotate / Scale):
   arrows, rings and handles appear on the selected object - drag them with the mouse. Everything is undoable (Ctrl+Z).
 - Properties: translation, rotation (degrees) and scale are all editable now.
 - Lights are editable: type, color (R G B or #hex), ambient color, intensity, radius, falloff, dynamic flag.
   Cameras: field of view, near / far, orthographic and width.
 - New objects: Edit > Add (or Shift+A in the 3D view): Empty, Light (Point, Directional, Spot, Ambient, Sky), Camera.
   They appear at the point the view is looking at.
 - The selected camera's frustum is now small (a fixed fraction of the view distance instead of the size of the map).

BUILD 2 - what changed
 - Saving works for new-format scenes (v50+): File > Save Scene, and File > Export Scene (choose version)... which writes
   the scene with the version number you type into the header. The writer was verified by writing all 219 sample scenes
   and reading them back with an independent reader (the loaded data was identical). Imported groups still block saving.
 - Unity export: when you click "Export clip to Unity (.anim)" a dialog asks how the bone paths are built, because Unity
   shows "(Missing!)" when a path does not exist under the object that has the Animator. Choose: full joint chain,
   skip the first N levels (try 1 to drop UnrealRoot), or joint name only; an optional prefix; and a .paths.txt list of the
   written curve paths is saved next to the clip so you can compare it with the hierarchy in Unity.
 - Correction: particle emitter data IS inside the scene (ParticleEmitterNode data nodes, 56 of 56 emitters in the hangar
   scene resolve). Particle playback is the next step.

WHAT'S NEW IN THE PREVIOUS VERSION
 - Import of several scenes at once: File > Import Scenes (several .sc2)... Every imported scene keeps its own
   geometry (.scg), materials and textures and is added as a group node under the selected entity.
   Saving a scene that contains imports is blocked for now.
 - Settings window (Tools > Settings...): navigation style, lit mode, icon visibility (lights / cameras / effects /
   sounds / slots / landscape, or hide all), solo animations, path to Blender, controls cheat sheet, About.
 - Animation tab: the clip list is searchable - type part of a name; Enter selects the first match.
 - Solo animations: models that are stored as several clones of the same animated object (idle / kill / shot ...)
   show only one clone per group; picking another clone in the animation list shows it and hides the rest.
 - Baked animations stored inside the .sc2 (AnimationComponent + AnimationData data nodes) are played
   (world = invPose * keyMatrix * local * parentWorld, as in the engine's TransformSystem).
 - Transparent / alpha-tested materials keep texture alpha and are drawn after the opaque geometry.
 - Lit mode (View > Lit Mode): directional / point / ambient scene lights illuminate the models (WPF lighting, max 8 lights).
 - Blender 3.6 style navigation (MMB orbit, Shift+MMB pan, Ctrl+MMB zoom, wheel zoom, numpad 1/3/7 views with Ctrl for the
   opposite side, numpad 4/6/8/2 orbit, numpad 5 perspective/orthographic, Numpad . or F focus, Home frame all).
 - Export: File > Export Geometry to OBJ..., File > Send to Blender (needs blender.exe path), and
   Animation tab > Export clip to Unity (.anim) (Z-up right-handed -> Y-up left-handed, bone paths from the skeleton).
 - DVPL: all five types are read (0 raw, 1/2 LZ4, 3 zlib, 4 chunked LZ4).
 - The Debug Functions menu and "Export to Mitsuba" were removed. The whole interface is now in English.

EARLIER FEATURES
 - .sc2 of any version (classic 9..24 and new 50+ with KeyedArchive v2), .sc2.dvpl, .scg geometry, textures
   (png/jpg/bmp/tif/tga/dds BC1-3/pvr), landscape (.heightmap), flat icons for lights / cameras / effects / sounds / slots.
 - Armor mode: thickness per zone from the vehicle XML. Skeletal animation (.anim DVAC/ACC2) with CPU skinning.
 - Scene tree, properties (readable light / effect / camera / sound / skeleton data), scene info, library, undo/redo.

NOT DONE YET (planned)
 - FBX export (OBJ works; Blender import is via OBJ), glTF.
 - Material editor (editing material parameters) and the real PBR / normal map shading (WPF 3D has no per-pixel shaders;
   this needs a Direct3D renderer).
 - Particle effects playback (the sample scenes in chest_test contain ParticleEmitterNode data - a renderer is still to be written).
 - PNG/SVG icon set to replace the emoji glyphs; Icons\ICONS.txt lists the names.

Note: this code could not be compiled in the build environment (no .NET SDK there). Please send the text of any compiler error.
