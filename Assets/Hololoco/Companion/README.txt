The companion: a little character that lives around the edges of the screen (the monkey,
for now). It's there only in AR: on a drop, scanning for one, or looking at an item from
the bag; never on the map or its pages. The app shows and hides it (App.SetMode calls
Companion.Show), and its animation starts from the beginning each time it shows. Its own
camera draws it over the camera view, under the app's buttons. Later it will tell the
player things, coming in from any side with its own animation for each job.

All of its movement comes from its animations, played exactly as made in Cascadeur. By the
side of the screen the code only puts it in its place, facing the player, and adds no
motion, turning or mirroring of its own.

Fetching: when the player picks something up in AR (Pick it up, Capture, or tapping the
item), it goes and gets it before the item goes in the bag:

  1. Jumping   from hanging by the side of the screen, off it and down to the ground. The
               jump starts where Waving ends. While it lets go, its camera's lens changes to
               the AR camera's and it shrinks to its size in the world (World Height), both
               without changing how it looks; from then on it's in the real world. The code
               adds the fall from the phone down to the ground and turns it upright as it
               falls; the jump itself is as made. An item farther than Longest Walk: it jumps
               that much nearer to it.
  2. Walking   to the item. The walk cycle is in place, so the code moves it along at the
               pace of its steps (two steps a cycle, each as long as a foot's sweep) and
               turns it toward where it's going, on the spot when it's facing well away.
  3. The item goes up onto its head (no pick-up animation yet) and its ring fades.
  4. Walking   back toward the player, after turning around, until it's Back To metres
               away or has walked Longest Walk.
  5. Back by the side of the screen, waving, while the item flies into the bag. (No
               animation for getting back up yet, so it's a cut.)

Going from one animation to the next blends over Cross Fade seconds. The Fetching settings
are on the prefab. Animations it would use next, when there are some: picking up, turning
around, and jumping back up onto the screen.

  Monkey.prefab   the companion. Select it to change where it lives (Side, Along, Height,
                  Edge Bones, Inset), its animations, and how it fetches. The scene is
                  rebuilt from code on every build, so change the prefab, not the copy in
                  the scene.
  Animations/     Cascadeur exports for it: monkey_wave, monkey_SR_jump_back (plays once:
                  Loop Time is off) and monkey_walkCycle.

The model is the textured Tripo monkey in Assets/Hololoco/_Monkey. Animations are made on
the same rig in Cascadeur and exported as joints and animation only (no mesh needed); they
play on the textured model because the bone names match (Armature/Hips/...).

To add an animation: export it from Cascadeur as an FBX into Animations/. On import it's
set up to play on the monkey's rig (Assets/Editor/CompanionAnimations.cs): generic,
hierarchy kept, looping, and Cascadeur's x100 Armature scale taken out so the mesh doesn't
blow up. For one that plays once, like the jump, untick Loop Time on its clip. Then drag
the clip (the triangle under the .fbx) onto the prefab's Waving, Jumping or Walking.

Where it sits: Edge Bones are the bones that go at its side of the screen (now its left
elbow and left knee, which face the screen's right), and Inset is how far in from the side
they are, in its own heights; below 0 puts them past the side, off screen. Positions are
averaged over the animation and it's placed by them, not by where the animation has them
each frame, so the animation's own body movement shows as made.
