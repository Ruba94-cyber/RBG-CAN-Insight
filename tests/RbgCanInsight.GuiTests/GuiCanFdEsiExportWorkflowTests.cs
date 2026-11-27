using System.Buffers.Binary;
using RbgCanInsight.Domain;
using RbgCanInsight.TraceIO;
using Xunit;

namespace RbgCanInsight.GuiTests;

[Trait("Category", "WindowsFlaUI")]
public sealed class GuiCanFdEsiExportWorkflowTests
{
    [Fact]
    public void BlfExportOfUnknownEsi_CancelLeavesNoOutput()
    {
        using var ui = new GuiSession();
        var source = Path.Combine(ui.Root, "unknown-esi.pcap");
        WriteUnknownEsiPcap(source);
        ui.Navigate("nav.trace");
        ui.Click("trace.open");
        ui.ChooseFile(source);
        ui.AwaitStatus("Trace loaded:");

        var destination = Path.Combine(ui.Root, "cancelled.blf");
        ui.Click("trace.exportVisible");
        ui.ChooseFile(destination);
        ui.Until(() => ui.IsWindowOpen("Unknown CAN-FD ESI") ? "confirmation opened" : null,
            "unknown ESI confirmation");
        ui.AnswerMessageBox("Unknown CAN-FD ESI", buttonId: 7);

        Assert.False(File.Exists(destination));
        Assert.Equal(72, new FileInfo(source).Length - 40);
    }

    [Fact]
    public async Task BlfExportOfUnknownEsi_ExplicitConfirmationWritesActiveEsi()
    {
        using var ui = new GuiSession();
        var source = Path.Combine(ui.Root, "unknown-esi.pcap");
        WriteUnknownEsiPcap(source);
        ui.Navigate("nav.trace");
        ui.Click("trace.open");
        ui.ChooseFile(source);
        ui.AwaitStatus("Trace loaded:");

        var destination = Path.Combine(ui.Root, "confirmed.blf");
        ui.Click("trace.exportVisible");
        ui.ChooseFile(destination);
        ui.Until(() => ui.IsWindowOpen("Unknown CAN-FD ESI") ? "confirmation opened" : null,
            "unknown ESI confirmation");
        ui.AnswerMessageBox("Unknown CAN-FD ESI", buttonId: 6);

        ui.Until(() => File.Exists(destination) && new FileInfo(destination).Length > 0
            ? "BLF written" : null, "confirmed BLF export");
        var imported = await TraceImporter.ReadAllAsync(destination);
        var frame = Assert.Single(imported.CanFrames);
        Assert.True(frame.Flags.HasFlag(CanFrameFlags.FlexibleDataRate));
        Assert.False(frame.IsCanFdErrorPassive);
    }

    private static void WriteUnknownEsiPcap(string path)
    {
        // A classic little-endian pcap carrying one synthetic SocketCAN CAN-FD frame.
        // FDF is set and ESI is clear, so import must retain the frame with unknown ESI.
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);
        writer.Write(0xa1b2c3d4u); // magic
        writer.Write((ushort)2);
        writer.Write((ushort)4);
        writer.Write(0u); // timezone
        writer.Write(0u); // sigfigs
        writer.Write(65535u); // snap length
        writer.Write((uint)PcapngCanImporter.LinkTypeCanSocketCan);
        writer.Write(1u); // timestamp seconds
        writer.Write(0u); // timestamp microseconds
        writer.Write(72u); // captured packet bytes
        writer.Write(72u); // original packet bytes
        Span<byte> packet = stackalloc byte[72];
        BinaryPrimitives.WriteUInt32BigEndian(packet, 0x100);
        packet[4] = 1;
        packet[5] = 0x04; // FDF; BRS and ESI are clear
        packet[8] = 0x5A;
        writer.Write(packet);
    }
}
