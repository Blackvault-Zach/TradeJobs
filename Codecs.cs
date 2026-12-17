using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Network;

namespace TradeJobs;

/// <summary>
/// How the mod's commands cross between machines (a hosted or joined multiplayer game): each interface action is a command, and only commands
/// registered here reach the server's world from a client (the host's own game is a client of its own server too).
/// </summary>
static class Codecs
{
    const int MaxWho = 256;

    /// <summary>
    /// Registers every command of the mod, each logged when a server takes one from another machine.
    /// </summary>
    public static void Register(ModContext context)
    {
        context.RegisterCommand("sell-set-item", new SetItemCodec(), Check<SetItemCommand>(context, "sell-set-item"));
        context.RegisterCommand("sell-assign", new AssignSellerCodec(), Check<AssignSellerCommand>(context, "sell-assign"));
        context.RegisterCommand("sell-clear-inspected", new EmptyCodec<ClearInspectedCommand>(t => new ClearInspectedCommand { Tick = t }), Check<ClearInspectedCommand>(context, "sell-clear-inspected"));
        context.RegisterCommand("sell-refresh", new EmptyCodec<RefreshCommand>(t => new RefreshCommand { Tick = t }), Check<RefreshCommand>(context, "sell-refresh"));
        context.RegisterCommand("sell-far", new FarAnswerCodec(), Check<FarAnswerCommand>(context, "sell-far"));
        context.RegisterCommand("sell-copy", new CopySettingsCodec(), Check<CopySettingsCommand>(context, "sell-copy"));

        context.RegisterCommand("buy-set-item", new SetBuyItemCodec(), Check<SetBuyItemCommand>(context, "buy-set-item"));
        context.RegisterCommand("buy-assign", new AssignBuyerCodec(), Check<AssignBuyerCommand>(context, "buy-assign"));
        context.RegisterCommand("buy-clear-inspected", new EmptyCodec<ClearBuyInspectedCommand>(t => new ClearBuyInspectedCommand { Tick = t }), Check<ClearBuyInspectedCommand>(context, "buy-clear-inspected"));
        context.RegisterCommand("buy-refresh", new EmptyCodec<BuyRefreshCommand>(t => new BuyRefreshCommand { Tick = t }), Check<BuyRefreshCommand>(context, "buy-refresh"));
        context.RegisterSnapshotExtra("trade-view", new TradeExtraCodec());
        context.RegisterCommand("synced-settings", new SyncedCodec(), Check<SetSyncedCommand>(context, "synced-settings"));
        context.RegisterCommand("buy-copy", new BuyCopySettingsCodec(), Check<BuyCopySettingsCommand>(context, "buy-copy"));
    }

    /// <summary>
    /// The check a world makes of a command received from another machine: it is taken, and logged so a multiplayer game's log shows it arrived.
    /// </summary>
    static Func<World, T, bool> Check<T>(ModContext context, string name) where T : SimCommand =>
        (_, command) =>
        {
            context.Log($"networked command {name} from seat {command.Seat}");
            return true;
        };

    static void WriteId(BinaryWriter writer, CharacterId id)
    {
        writer.Write(id.Slot);
        writer.Write(id.Generation);
    }

    static CharacterId ReadId(BinaryReader reader) => new(reader.ReadInt32(), reader.ReadInt32());

    static void WriteOptional(BinaryWriter writer, CharacterId? id)
    {
        writer.Write(id is not null);
        if (id is { } value) WriteId(writer, value);
    }

    static CharacterId? ReadOptional(BinaryReader reader) => reader.ReadBoolean() ? ReadId(reader) : null;

    static void WriteList(BinaryWriter writer, IReadOnlyList<CharacterId> who)
    {
        int count = Math.Min(who.Count, MaxWho);
        writer.Write(count);
        for (int i = 0; i < count; i++) WriteId(writer, who[i]);
    }

    static List<CharacterId> ReadList(BinaryReader reader)
    {
        int count = reader.ReadInt32();
        if (count < 0 || count > MaxWho) throw new InvalidDataException("too many characters");

        var who = new List<CharacterId>(count);
        for (int i = 0; i < count; i++) who.Add(ReadId(reader));
        return who;
    }

    sealed class EmptyCodec<T>(Func<long, T> make) : ICommandCodec<T> where T : SimCommand
    {
        public void Write(BinaryWriter writer, T command) { }

        public T Read(BinaryReader reader, long tick) => make(tick);
    }

    sealed class SyncedCodec : ICommandCodec<SetSyncedCommand>
    {
        public void Write(BinaryWriter writer, SetSyncedCommand command) => TradeExtraCodec.WriteStrings(writer, command.Values);

        public SetSyncedCommand Read(BinaryReader reader, long tick) => new(TradeExtraCodec.ReadStrings(reader)) { Tick = tick };
    }

    sealed class FarAnswerCodec : ICommandCodec<FarAnswerCommand>
    {
        public void Write(BinaryWriter writer, FarAnswerCommand command)
        {
            WriteId(writer, command.Who);
            writer.Write(command.Choice);
        }

        public FarAnswerCommand Read(BinaryReader reader, long tick) => new(ReadId(reader), reader.ReadInt32()) { Tick = tick };
    }

    sealed class SetItemCodec : ICommandCodec<SetItemCommand>
    {
        public void Write(BinaryWriter writer, SetItemCommand command)
        {
            WriteId(writer, command.Who);
            writer.Write(command.Text ?? "");
            WriteOptional(writer, command.Trader);
        }

        public SetItemCommand Read(BinaryReader reader, long tick) => new(ReadId(reader), reader.ReadString(), ReadOptional(reader)) { Tick = tick };
    }

    sealed class SetBuyItemCodec : ICommandCodec<SetBuyItemCommand>
    {
        public void Write(BinaryWriter writer, SetBuyItemCommand command)
        {
            WriteId(writer, command.Who);
            writer.Write(command.Text ?? "");
            WriteOptional(writer, command.Trader);
        }

        public SetBuyItemCommand Read(BinaryReader reader, long tick) => new(ReadId(reader), reader.ReadString(), ReadOptional(reader)) { Tick = tick };
    }

    sealed class AssignSellerCodec : ICommandCodec<AssignSellerCommand>
    {
        public void Write(BinaryWriter writer, AssignSellerCommand command)
        {
            WriteList(writer, command.Who);
            writer.Write(command.Site ?? "");
        }

        public AssignSellerCommand Read(BinaryReader reader, long tick) => new(ReadList(reader), reader.ReadString()) { Tick = tick };
    }

    sealed class AssignBuyerCodec : ICommandCodec<AssignBuyerCommand>
    {
        public void Write(BinaryWriter writer, AssignBuyerCommand command)
        {
            WriteList(writer, command.Who);
            writer.Write(command.Site ?? "");
        }

        public AssignBuyerCommand Read(BinaryReader reader, long tick) => new(ReadList(reader), reader.ReadString()) { Tick = tick };
    }

    sealed class CopySettingsCodec : ICommandCodec<CopySettingsCommand>
    {
        public void Write(BinaryWriter writer, CopySettingsCommand command)
        {
            WriteId(writer, command.Who);
            writer.Write(command.Text ?? "");
        }

        public CopySettingsCommand Read(BinaryReader reader, long tick) => new(ReadId(reader), reader.ReadString()) { Tick = tick };
    }

    sealed class BuyCopySettingsCodec : ICommandCodec<BuyCopySettingsCommand>
    {
        public void Write(BinaryWriter writer, BuyCopySettingsCommand command)
        {
            WriteId(writer, command.Who);
            writer.Write(command.Text ?? "");
        }

        public BuyCopySettingsCommand Read(BinaryReader reader, long tick) => new(ReadId(reader), reader.ReadString()) { Tick = tick };
    }
}
