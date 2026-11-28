The companion: a little character that lives around the edges of the screen (the monkey,
for now). It's there only in AR: on a drop, scanning for one, or looking at an item from
the bag; never on the map or its pages. The app shows and hides it (App.SetMode calls
Companion.Show), and its animation starts from the beginning each time it shows. Its own
camera draws it over the camera view, under the app's buttons. Later, when the player
taps a drop, it will jump down, walk to the drop and fetch it, and it will tell the player
things, coming in from any side with its own animation for each job.

All of its movement comes from its animations, played exactly as made in Cascadeur. The
code only puts it in its place by a side of the screen, facing the player, and adds no
motion, turning or mirroring of its own.

  Monkey.prefab   the companion. Select it to change where it lives (Side, Along, Height,
                  Edge Bones, Inset) and which animation it plays. The scene is rebuilt from code on
                  every build, so change the prefab, not the copy in the scene.
  Animations/     Cascadeur exports for it.

The model is the textured Tripo monkey in Assets/Hololoco/_Monkey. Animations are made on
the same rig in Cascadeur and exported as joints and animation only (no mesh needed); they
play on the textured model because the bone names match (Armature/Hips/...).

To add an animation: export it from Cascadeur as an FBX into Animations/. On import it's
set up to play on the monkey's rig (Assets/Editor/CompanionAnimations.cs): generic,
hierarchy kept, looping, and Cascadeur's x100 Armature scale taken out so the mesh doesn't
blow up. Then drag the clip (the triangle under the .fbx) onto the prefab's Waving.

Where it sits: Edge Bones are the bones that go at its side of the screen (now its left
elbow and left knee, which face the screen's right), and Inset is how far in from the side
they are, in its own heights; below 0 puts them past the side, off screen. Positions are
averaged over the animation and it's placed by them, not by where the animation has them
each frame, so the animation's own body movement shows as made.
