#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace LiveTests;

// Without RimWorld types, so the runner's tests compile this file too and test it outside the game.
internal static class TradeCounts
{
    /// <summary>
    /// How much of each of a def's rows in a trade to move for <paramref name="count"/> in all: more than 0 buys and less
    /// than 0 sells, as in the trade window. The rows, such as one per quality, are used up in their order.
    /// <paramref name="rows"/> holds what the trader and the colony have of each. Fails when the side that gives has less.
    /// </summary>
    public static int[] Spread(string def, int count, IReadOnlyList<(int Trader, int Colony)> rows)
    {
        var held = rows.Select(r => count > 0 ? r.Trader : r.Colony).ToList();
        if (Math.Abs(count) > held.Sum())
            throw new InvalidOperationException(count > 0
                ? $"The trader has {held.Sum()} {def}, not {count} to buy"
                : $"The colony can sell {held.Sum()} {def}, not {-count}: only what lies in the home area or a storage counts, "
                    + "and for a ship what lies near a powered trade beacon");
        var left = Math.Abs(count);
        return held.Select(h =>
        {
            var part = Math.Min(left, h);
            left -= part;
            return count > 0 ? part : -part;
        }).ToArray();
    }
}
