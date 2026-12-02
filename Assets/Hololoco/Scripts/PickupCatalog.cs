// Which pickup prefab shows a drop in AR. The rules are checked from the top, and the
// first one that matches wins, so narrow rules (found events) go above broad ones.
// A rule with no prefab is skipped. If nothing matches, the fallback is used.
//
// The asset is Assets/Hololoco/Pickups/Resources/Pickup Catalog.asset, loaded from
// Resources so the scene that HololocoSetup rebuilds on every build always finds it.
// Hololoco > Make Pickup Prefabs makes it, with one rule per kind and rarity.

using System;
using UnityEngine;

namespace Hololoco
{
    [CreateAssetMenu(menuName = "Hololoco/Pickup Catalog", fileName = "Pickup Catalog")]
    public class PickupCatalog : ScriptableObject
    {
        public const string ResourceName = "Pickup Catalog";

        public enum Kind { Any, Offer, Message, Object }
        public enum Rarity { Any, Common, Uncommon, Rare }
        public enum Source
        {
            Any,
            /// <summary>A drop someone placed.</summary>
            Drop,
            /// <summary>A real event around town that Hololoco found and staff approved.</summary>
            FoundEvent,
            /// <summary>An item a player left on the map.</summary>
            LeftItem,
        }

        [Serializable]
        public class Rule
        {
            [Tooltip("Just a label for this list.")]
            public string Name;
            public Kind Kind;
            [Tooltip("Only offers have a rarity; anything else counts as common.")]
            public Rarity Rarity;
            public Source Source;
            public Pickup Prefab;

            public bool Matches(DropInfo d) =>
                (Kind == Kind.Any || Kind == KindOf(d)) &&
                (Rarity == Rarity.Any || Rarity == RarityOf(d)) &&
                (Source == Source.Any || Source == SourceOf(d));
        }

        public Rule[] Rules = Array.Empty<Rule>();
        [Tooltip("Used when no rule matches.")]
        public Pickup Fallback;

        /// <summary>The prefab for a drop: the first matching rule's, else the fallback.</summary>
        public Pickup PrefabFor(DropInfo drop)
        {
            foreach (var rule in Rules)
                if (rule != null && rule.Prefab != null && rule.Matches(drop)) return rule.Prefab;
            return Fallback;
        }

        public static PickupCatalog Load() => Resources.Load<PickupCatalog>(ResourceName);

        public static Kind KindOf(DropInfo d) => d.Type switch
        {
            "offer" => Kind.Offer,
            "message" => Kind.Message,
            _ => Kind.Object,
        };

        public static Rarity RarityOf(DropInfo d) => d.Rarity switch
        {
            "rare" or "ultra_rare" or "legendary" => Rarity.Rare,
            "uncommon" => Rarity.Uncommon,
            _ => Rarity.Common,
        };

        public static Source SourceOf(DropInfo d) =>
            d.Found != null ? Source.FoundEvent : d.Loose ? Source.LeftItem : Source.Drop;
    }
}
