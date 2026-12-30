using System;
using System.Collections.Generic;
using Multiplayer.Client;
using Multiplayer.Client.Persistent;
using RimWorld;
using Verse;
using MP = Multiplayer.Client.Multiplayer;

namespace LiveTests;

// Trades in a Multiplayer game: sessions that every game has, whether or not its player has the window open. A count is a
// buffered sync field and the deal a sync method, which Multiplayer's window sends; these go the same way without drawing.
public static partial class Actions
{
    private static void RegisterTrades()
    {
        Sync.RegisterSyncMethod(typeof(Actions), nameof(BringTrader));
        OpenTrades = SessionTrades;
        InTrade = InSession;
        SetTradeRows = SyncTradeRows;
        AcceptDeal = AcceptInSession;
    }

    // Loops, not lambdas over MpTradeSession (see RegisterModules).
    private static List<OpenTrade> SessionTrades()
    {
        if (MP.Client == null) return WindowTrades();
        var trades = new List<OpenTrade>();
        // A joining game is playing a moment before it has its world's sessions.
        if (MP.game?.worldComp == null) return trades;
        foreach (var session in MP.WorldComp.trading)
            trades.Add(new OpenTrade
            {
                Trader = session.trader, Negotiator = session.playerNegotiator, Deal = session.deal, GiftMode = session.giftMode, Session = session,
            });
        return trades;
    }

    private static void InSession(OpenTrade trade, Action work)
    {
        if (trade.Session is not MpTradeSession session)
        {
            work();
            return;
        }
        MpTradeSession.SetTradeSession(session);
        try
        {
            // As the window does before it draws: things came or went since the trade opened.
            if (session.deal.ShouldRecache) session.deal.Recache();
            work();
        }
        finally
        {
            MpTradeSession.SetTradeSession(null);
        }
    }

    private static void SyncTradeRows(OpenTrade trade, List<(Tradeable Row, int Count)> rows)
    {
        foreach (var (row, count) in rows)
        {
            // What Multiplayer puts around the window's count buttons and box. It takes the change back here and sends it a
            // moment later, so the count shows in both games once the command ran.
            SyncFieldUtil.FieldWatchPrefix();
            if (trade.Session is MpTradeSession session)
                SyncFields.SyncTradeableCount.Watch(new MpTransferableReference(session, row));
            row.AdjustTo(count);
            SyncFieldUtil.FieldWatchPostfix();
        }
    }

    private static void AcceptInSession(OpenTrade trade)
    {
        if (trade.Session is not MpTradeSession)
        {
            AcceptInWindow(trade);
            return;
        }
        Require(SyncFieldUtil.bufferedChanges[(SyncField)SyncFields.SyncTradeableCount].Count == 0,
            "This game has not sent the trade's counts yet; wait until both games' snapshots show them under \"trades\"");
        // While its window draws, Multiplayer turns the deal's execution into the session's command.
        TradingWindow.drawingTrade = Find.WindowStack.WindowOfType<TradingWindow>() ?? new TradingWindow();
        try
        {
            trade.Deal.TryExecute(out _);
        }
        finally
        {
            TradingWindow.drawingTrade = null;
        }
    }
}
