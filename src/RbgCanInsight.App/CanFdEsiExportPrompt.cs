using System.Windows;
using RbgCanInsight.Domain;
using RbgCanInsight.TraceIO;

namespace RbgCanInsight.App;

internal static class CanFdEsiExportPrompt
{
    public static bool TryChoose(
        Window? owner,
        IEnumerable<CanFrame> frames,
        out UnknownCanFdEsiExportPolicy policy) =>
        CanFdEsiExportPolicySelector.TryChoose(frames, count =>
            MessageBox.Show(owner,
                $"{count:N0} CAN-FD frame(s) have no recorded ESI. Continue by writing ESI=0 (Error Active) for those unknown frames? This is a lossy assumption.",
                "Unknown CAN-FD ESI",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) == MessageBoxResult.Yes,
            out policy);
}
