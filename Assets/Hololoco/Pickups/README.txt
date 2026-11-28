AR pickups: how a drop looks when it's shown in AR.

The drop's own 3D model (a ready-made object or the business's upload) is downloaded
when it's shown and goes into the prefab's Model Slot. Everything around it is here.

  Pickup.prefab        the base. Change it and every variant follows, except for the
                       settings a variant overrides (shown in bold in the inspector).
  Offer Common         variants, one per kind and rarity. Uncommon and Rare add
  Offer Uncommon       sparkles; Rare also has a taller beam and a livelier pop.
  Offer Rare
  Message
  Object               sized from the drop's own placed size
  Event                real events around town that Hololoco found
  Gem.prefab           drag into a variant's Reveal Gem to have the model break out of
                       a gem (off everywhere for now)
  Resources/Pickup Catalog   which prefab each drop gets: the first rule that matches

Colours come from the app's skin (rarity colours for offers), so leave the materials
white.

To make a new look: right-click Pickup.prefab (or a variant) > Create > Prefab Variant,
change it, then add a rule for it in Pickup Catalog above the broader rules. Rules can
also match left items (things players dropped on the map) if they should look different.

Hololoco > Make Pickup Prefabs remakes anything here that's been deleted. It never
changes files that already exist.
