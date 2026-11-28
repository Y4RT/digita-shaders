# DIGITA 0.9.27 (gloss no longer fades / cuts off when looking down)

Shader change: REBUILD THE GTSHADER BUNDLE in Unity (Assets/Editor/BuildGTShaderBundle.cs <- UnityEditorScript/BuildGTShaderBundle.cs.txt,
GT Shader > Build Bundle, copy gtshader into BepInEx\plugins\GTShaderMod\). The DLL only changes its version number.
- The reflection was fully on only until you looked ~53 degrees down and was gone by ~80, which made a visible ring around your
  feet. It now only fades in the last few degrees before straight down.
- Where a reflection ray finds nothing on screen (always the case looking down - the reflected sky/ceiling is behind you), the
  fallback colour now includes the average colour of what is on screen, so it matches the parts that do have a reflection.
- The strength no longer drops as sharply between "reflection found" and "not found".
- The silhouette mask is softer, so flat floors seen at a steep angle don't get a jagged cut-off line.

# DIGITA 0.9.26 (resize without scaling text)

0.9.26: dragging the bottom-right corner now changes the panel WIDTH (left/right, 320-1200 px) and HEIGHT (up/down) and never scales the text, so a wider panel gives long labels more room. The "Menu size" slider is gone. Saved as UI > Panel Width / Panel Height.

# DIGITA 0.9.25 (menu moves up/down; height)

0.9.25: the panel was always full screen height, so it had nowhere to move vertically (it just got shorter). Now the panel keeps its height and stays fully on screen: drag the bottom-right corner up/down to make it shorter (then drag the title area up/down to place it), left/right to change the size. Saved as UI > Panel Height. Reset button restores full height.

# DIGITA 0.9.24 (movable, resizable menu; drag fix)

0.9.24: dragging now uses the menu's own mouse events (the game's input system returned no mouse state, so holding the grip did nothing).

The menu panel can now be moved and resized with the mouse - no windowed mode needed.
- Drag the title area (top of the panel, around the DIGITA name) to move it anywhere.
- Drag the dotted corner at the bottom-right to make it bigger or smaller (also UI tab > Menu size, 0.6 - 1.6).
- UI tab > "Reset menu position and size" puts it back.
Position and size are saved in the .cfg (UI > Panel X / Panel Y / Menu Size).
The forced-windowed / resizable-window controls from 0.9.21-0.9.22 are removed from the menu and no longer run (Window.cs is kept but unused).
Rebuild the DLL only.

# DIGITA 0.9.22 (windowed fix, shorter labels; 0.9.21 forced windowed; includes 0.9.20: resizable window, .apng and video skies)

- Camera tab > Window > "Force windowed" (off by default): Gorilla Tag starts fullscreen, so this switches it to a normal
  window (720p / 900p / 1080p / 1440p; if Unity ignores the request the mod restyles the window itself) and back to fullscreen when you turn it off. The size is applied
  when you change it, so dragging the window edge afterwards is not undone.
- Camera tab > Window > "Resizable window" (on by default): adds a resize border and maximize button to the game window.
  Works in WINDOWED mode only (use Force windowed). Re-applied automatically after mode changes.
- Sky > Custom image: .apng files are now listed (before, only .png/.jpg were). An animated PNG shows its FIRST frame only;
  the status line says so. For a moving sky use a video.
- Sky > Custom image: .mp4 (H.264), .webm, .mov, .m4v, .avi, .wmv in the skies folder now play as a looping, muted 360 sky.
  Use a 2:1 (equirectangular) video, 4096x2048 max (2048x1024 is much lighter on FPS). Needs the game to have Unity's
  video module; if it doesn't, the Sky tab says so.
Rebuild the DLL only (new file: Window.cs).

# DIGITA 0.9.19 (sky not detected with "Game sky")

The log showed Sky style = "Game sky". The game's sky is "Standard Sky", a 700 m dome around you that writes depth, so the
depth-based sky mask (and sun rays) can't see any sky behind it. The mod only hid that dome when a sky style was picked.
- The dome is now also hidden while "Debug: show sky mask" is on, so the mask works even on "Game sky".
- Hidden sky objects are switched off every frame (the game could turn them back on between 2-second scans).
- Diagnostics now list "Would hide as sky" lines (what the mod would hide, whatever the style) and say when the style is Game sky.
- The Sky tab tells you when the style is Game sky.
Rebuild the DLL only.

# DIGITA 0.9.18 (small sky spheres)

Many games draw the sky as a SMALL sphere that follows your head (20-50 m across, drawn first), and 0.9.17 ignored anything
under 60 m. Now:
- Scan for sky objects also lists anything drawn as "background" and anything 3 m+ that surrounds you, and puts
  BACKGROUND-queue objects first. It shows how many objects it looked at and writes the list to the log ([SkyScan] lines).
- Auto-detect sky dome now also hides any collider-free object around you that is drawn as background, whatever its size.
- Diagnostics (Camera tab > Run diagnostics) now list every camera, and every object around you or drawn as background with
  its material, shader and texture name ("Around/background" lines), so the sky can be found even if it's tiny.
Rebuild the DLL only.

# DIGITA 0.9.17 (find the game's sky model)

The game's sky is a real model with a texture, and 0.9.16 only found it if its name said "sky". Now:
- Auto-detect sky dome (Sky tab, on by default): hides a huge, roughly round model that surrounds you, has no collider and is
  drawn from the inside (inside-out mesh, front faces culled, flipped scale or drawn as background), whatever it is called.
  Map pieces have colliders, so they are left alone.
- Scan for sky objects (Sky tab): lists the big objects near you (the ones around you with no collider come first). Press
  Hide on the one that is the sky and it stays hidden (saved in the .cfg as Sky > Hide Objects); press Show to bring it back
  (saved as Keep Objects). A sky style must be picked first. Objects are matched by name and only if they are 60 m or bigger.
- Diagnostics now also say whether each big object has a collider.
Rebuild the DLL only (the gtshader file does not change).

# DIGITA 0.9.16 (hide Gorilla Tag's sky)

Gorilla Tag draws its sky as objects, which covered the new sky. While a sky style is on, the mod now switches those
objects off (Sky tab > "Hide Gorilla Tag's sky", on by default) and switches them back on when you pick "Game sky".
It hides big objects (150 m+) whose name, material or shader contains "sky", so map pieces are never touched. The Sky tab
shows how many it hid, and the log/diagnostics list their names. If the old sky still shows, run diagnostics and send the
log: the "Big object" lines show what to add to Sky > Hide Names in the .cfg (comma-separated words).
Needs the NEW gtshader from 0.9.14+ (the sky is never hidden with an old one, so it can't go black). Rebuild the DLL.

# DIGITA 0.9.15 (sky troubleshooting)

If the sky / sun rays do nothing, the game is almost always still loading an OLD gtshader:
 1. Unity: replace Assets/Editor/BuildGTShaderBundle.cs with UnityEditorScript/BuildGTShaderBundle.cs.txt (renamed to .cs).
 2. GT Shader > Build Bundle. The Console must end with "[GT Shader] Built: ...". A red "[GT Shader] ... has errors"
    means nothing was built - send me the red lines.
 3. Copy GTShaderBuild\gtshader over BepInEx\plugins\GTShaderMod\gtshader (check the file's date changed).
 4. In game: Sky tab should NOT say "Needs the updated 'gtshader' file". Camera tab > Run diagnostics writes the list
    of shaders in your gtshader ("gtshader contains shaders: ...") - it must include Hidden/DIGITA/Sky.
New: Sky tab > "Debug: show sky mask" paints everything the mod sees as sky pink. Diagnostics no longer crash and now
list how the map draws its sky. Rebuild the bundle and the DLL.

# DIGITA 0.9.14 (sky changer + sun rays)

New Sky tab.
- Style (use < >): Game sky, Clear day, Sunset, Night (stars + moon), Aurora, Overcast, Space, Sakura, Custom image.
  Brightness, Rotation (turns clouds/stars/images), Blend (mix with the game's sky) and Tint.
  Gloss and puddle reflections pick up the new sky's colour.
- Custom image: put 360 panorama .png/.jpg files (2:1, e.g. 4096x2048, often called "equirectangular" or "HDRI preview")
  in BepInEx\plugins\GTShaderMod\skies\ (the folder is created on first launch), press "Refresh image list", pick with < >.
- Sky layer: "Behind" draws the new sky before clouds/rain, so the storm still shows in front of it. If the sky doesn't
  change at all, set it to "On top" (then clouds are covered). If neither works, send me the log.
- Sun rays: light shafts that stream through gaps in trees, buildings and dark clouds when you look toward the sun.
  Intensity, Length, Ray color. Fewer samples at the VR performance level.
The sky and rays are shaders, so REBUILD THE GTSHADER BUNDLE in Unity (same steps as 0.9.13; the script now also makes
DigitaSky.shader and DigitaSky.hlsl in Assets/GTShader) AND rebuild the DLL.

# DIGITA 0.9.13 (Stream mode reworked, VR gloss line fixed)

Stream mode (F8 / Camera tab) no longer changes ANY of your settings (no window resize, no FPS cap, no lighter effects,
no one-eye mirror). Instead it makes Windows give the game more of your PC while you share your screen:
- Priority: Above normal (default) or High. High can make Discord's own stream choppier on weaker CPUs.
- Turns off Windows power throttling / "efficiency mode" for the game, which Windows 11 applies when you click into Discord.
- 1 ms timer, so frames are paced evenly even when the game window isn't focused.
- Keeps the game running at full speed in the background.
Turning it off puts everything back.

VR gloss line: at the VR performance level reflection rays only take 8 steps, so past a certain distance the rays stopped
reaching anything and the reflection cut off in a hard line. Reflections now fade out smoothly as rays run out of steps.
This fix is in the shader, so REBUILD THE GTSHADER BUNDLE in Unity (replace Assets/Editor/BuildGTShaderBundle.cs with
UnityEditorScript/BuildGTShaderBundle.cs.txt, then GT Shader > Build Bundle, then copy gtshader into
BepInEx\plugins\GTShaderMod\) AND rebuild the DLL.

# DIGITA 0.9.12 (Stream mode for Discord)

Camera tab > Stream mode (or press F8). Turn it on before you share Gorilla Tag in Discord, so you lose far fewer FPS:
- Window: makes the game window 720p, 900p or 1080p (windowed). Discord only sends 720p/1080p anyway, so a bigger
  window is wasted work for Discord to copy and shrink every frame. "Keep" leaves your window alone.
- One-eye mirror (VR): the PC window shows only your left eye, which is cheaper and looks normal on stream.
- FPS cap (playing on desktop, not VR): 30 or 60 leaves room on your GPU for Discord's encoder, so no stutter.
  In VR the headset sets the frame rate, so the cap does nothing there.
- Lighter effects: uses the VR performance level while streaming (your own setting isn't changed).
- Hide corner pill: keeps the DIGITA pill off your stream (the menu still opens with Tab).
Turning stream mode off puts your window size, mirror and FPS settings back. If you quit while streaming, the original
window size is kept in BepInEx\config\digita_stream_restore.txt and comes back when you turn stream mode off.
For the best result in Discord: share the Gorilla Tag WINDOW (not your whole screen), and in Settings > Voice & Video
turn on hardware acceleration / the H.264 hardware encoder so your graphics card encodes the stream instead of your CPU.
Rebuild the DLL only.

# DIGITA 0.9.11 (real storm clouds, quieter thunder, ring text)

Clouds: they no longer follow your head. They hang in the world, so when you move they shift and pass overhead like real
clouds (they only follow you slowly once you are far from where the storm started). They are also rebuilt from lumpy cloud
masses (flat dark bottoms, domed tops, small puffs on top) instead of loose flat sprites; each puff is lit by where it
sits in its mass, the 16 puff textures have no baked light direction and are randomly turned, and the tower, anvil, deck
and horizon wall are all made this way. "Cloud size" and "Cloud direction" still work; VR level still uses fewer puffs.
Depth of field: the cameras now ask URP for the depth texture while DOF is on (before, it only existed while the fog/gloss/AO
pass was running, so DOF could show nothing). Note DOF only works at Performance level High or Mid, and URP's Gaussian blur is
capped (Max blur above ~1.5-2 does nothing more), so it is a gentle effect.
Thunder is quieter (ThunderGain at the top of the sound section in Storm.cs). The ring letters on the loading screen now lie
flat in the ring's plane (GlyphK in Intro.cs). Rebuild the DLL only.

# DIGITA 0.9.10 (storm right over the map)

The supercell is now much closer and fills far more of the sky: its dark base and tower start about 100 m from you, the anvil
spreads over your head, and there are roughly 3x as many clouds (a deck right above the map, low scud, and a wall of cloud
around the horizon). New "Cloud size" slider (Weather > Thunderstorm) makes the whole storm bigger or smaller.
The bright cloud tops are dimmer so bloom doesn't wash them out, and the lightning only brightens them a little.
If the clouds still look hazy: the Fog setting "Sky fog" tints everything that is sky, clouds included. Turn it down (the
Thunderstorm preset now uses 0.2) or turn fog off. VR level uses about half the puffs; if the frame rate drops, lower Cloud density.
Rebuild the DLL only.

# DIGITA 0.9.9 (supercell clouds)

The flat cloud sheet is replaced by a real storm: a dark flat base with a lowered wall cloud, a tall updraft tower that is dark
at the bottom and sunlit at the top, a spreading anvil, a grey rain shaft, and a cloud deck drifting overhead. The clouds are
soft shaded puffs, not a flat texture. Lightning lights them from inside (a glow appears where each bolt starts, and the whole
mass flashes in the lightning colour), and most bolts come out of the storm's side of the sky.
Weather tab > Thunderstorm: "Storm direction" (0-360) turns the supercell to face a different way; "Cloud color" recolours
the whole storm (the sunlit tops are a pale version of it); "Cloud density" fades it. VR performance level uses fewer puffs.
Rebuild the DLL only.

# DIGITA 0.9.8 (storm clouds)

The thunderstorm now brings dark clouds: two layers high above you that roll in when the storm starts, drift with the wind
and fade out toward the horizon, so you can see where the rain and lightning come from. Bolts start inside the clouds and the
clouds light up with every flash. Weather tab > Thunderstorm: "Storm clouds" switch, "Cloud density" and "Cloud color".
Performance level VR uses one cloud layer instead of two. Rebuild the DLL only.

# DIGITA 0.9.7 (thunderstorm)

New: Weather tab > Thunderstorm. Heavy wind-blown rain in slow gusts, lightning bolts in the sky with a screen flash,
thunder that arrives after the flash (the further the strike, the later), and a darker, greyer world while it lasts.
- Lightning color and Rain color are colour pickers (red/green/blue sliders) - try red or purple lightning.
- Intensity, Lightning rate (0 = no lightning), Flash brightness, Darkness, Show lightning bolts (off = flashes only).
- "Strike now" fires one bolt so you can test colours without waiting. Rain & thunder sound has its own volume
  (the rain sound also plays for the normal Rain switch). Everything is synthesized, no audio files.
- New built-in preset "Thunderstorm" (also turns on fog, wetness and puddles).
- The flash uses post-processing, so it needs the 'gtshader' file (no Unity rebuild needed - the DLL is enough).
  Without it you get a plain screen tint instead. If fog is on, the fog flashes too.
- Rebuild the DLL only; the gtshader file does not change.

# DIGITA 0.9.6 (new loading screen)

The loading screen now matches the menu: a planet whose ring spells DIGITA, and a rounded card with the menu's
traffic-light dots and a smooth pill loading bar, all in the current theme colour. No more ASCII.
Change IntroLength at the top of Intro.cs to make it longer or shorter. Esc still skips.

# DIGITA 0.9.5 (performance test: groups)

The performance test now also switches whole groups off one after another (weather, quality override, lighting,
world shader, post effects, shader bundle), because effects that share a full-screen pass only get cheaper once ALL
of them are off. It also shows how much the mod costs with every effect off but the mod still switched on.

# DIGITA 0.9.4 (more reliable performance test)

The performance test now waits until the frame time has settled after each change (switching the bundle or the master
switch makes the game rebuild its renderer, which stalls for a moment), uses the median frame time, and measures your
starting settings again at the end to show how noisy the run was. It takes 1-2 minutes.

# DIGITA 0.9.3 (performance test)

Camera tab > Performance test: measures your frame time with your settings, with everything off, then with each
feature turned off one at a time, and shows what each one costs (about 50 seconds; Esc cancels; settings are restored).
Stand still in a normal spot while it runs. "Copy results" puts the report on your clipboard; it is also in the BepInEx log.
The corner pill now shows frame time (ms) next to FPS. The test report also shows how much CPU the mod's own scripts and menu use.

# DIGITA 0.9.2 (performance fixes)

- "Shader enabled" off now really means off: cameras go back to exactly how the game had them
  (no forced post-processing pass, no per-frame volume updates), so it costs nothing.
- Changing a setting no longer re-applies everything immediately. Many changes in one frame
  (like dragging a slider) are batched into one update per frame.
- Camera setup is now done once per camera instead of re-running reflection every second.
- Sliders never rewrite a value you haven't touched.

# DIGITA 0.9.1 (ASCII loading screen, FPS counter, snappier menu)

- Loading screen: ASCII logo that decodes out of random symbols, an ASCII progress bar, one status line. Esc skips.
  Change IntroLength at the top of Intro.cs to make it longer or shorter.
- FPS counter: shown in the corner pill next to the key hint (updates twice a second).
  Turn it off in the UI tab ("Show FPS counter") or in the .cfg (UI > Show FPS).
- Menu speed: far fewer draw calls and no per-frame garbage, rows that are scrolled off-screen aren't drawn.
- Menu clicks: switches, nav rows, the traffic-light dots and the theme dots now react the moment you press,
  and the whole switch row (not just the little switch) is clickable. Sliders have a taller grab area.

# DIGITA 0.9.0 (sidebar menu)

Menu is a floating sidebar that slides out from the left edge (menu key, or click the pill on the edge).
Top-left dots: red = close, yellow = shader on/off, green = save settings. Every tab has its own coloured dot. Esc closes it.

# DIGITA 0.8.8 (no gloss cutoff line)

Gloss is now a real screen-space reflection: Schlick fresnel, refined ray hits, dim fallback (no milky veil).
Rebuild the gtshader bundle in Unity AND rebuild the DLL. Test: Menu > Glossy surfaces > Mirror look 0 vs 1 should change the look clearly.

# DIGITA 0.8.3

Fixes the boot crash: the old "legacy fog" fallback (used when the world shader is missing) is now off by default.

IMPORTANT - your gtshader file is out of date (the boot log said "world shader: not in bundle").
Gloss, fog, puddles and AO all live in that shader, so none of them work until you rebuild it:
 1. In your Unity 6000.2.9f1 project, replace Assets/Editor/BuildGTShaderBundle.cs with
    UnityEditorScript/BuildGTShaderBundle.cs.txt (rename it to .cs).
 2. Menu: GT Shader > Build Bundle. If the Console shows red errors, send them to me.
 3. Copy the new gtshader (Unity project\GTShaderBuild\gtshader) over the old one in
    Gorilla Tag\BepInEx\plugins\GTShaderMod\
 4. Launch. Menu > World tab should say "World shader: ready".

The crash trail file BepInEx\GTShaderMod_boot.log is still written each launch.
