using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using RbgCanInsight.App.Common;
using Xunit;

namespace RbgCanInsight.GuiTests;

/// <summary>Small helpers of the app checked inside the test process, without opening the app.</summary>
public sealed class TableAndWindowHelpersTests
{
    private sealed class Row(int id) : IRowIdentity
    {
        public int Id { get; } = id;
        public object RowKey => Id;
    }

    private sealed class Table
    {
        public readonly ObservableCollection<object> Rows = [];
        public readonly DataGrid Grid = new() { AutoGenerateColumns = false };

        public Table(Func<int, object> row)
        {
            Fill(row);
            KeepSelectedRow.SetEnabled(Grid, true);
            Grid.ItemsSource = Rows;
            Grid.Measure(new Size(600, 400));
            Grid.Arrange(new Rect(0, 0, 600, 400));
            Pump();
        }

        public void Fill(Func<int, object> row, int count = 10)
        {
            Rows.Clear();
            for (var i = 0; i < count; i++) Rows.Add(row(i));
            Pump();
        }

        public int? Selected => (Grid.SelectedItem as Row)?.Id;
    }

    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static void OnUiThread(Action test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { test(); }
            catch (Exception ex) { failure = ex; }
            // A thread left with a dispatcher that no longer pumps would block calls made to it.
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new Xunit.Sdk.XunitException(failure.ToString());
    }

    [Fact]
    public void TheLastChoiceComesBackWhenTheRowsAreBuiltAgain() => OnUiThread(() =>
    {
        var table = new Table(i => new Row(i));
        table.Grid.SelectedItem = table.Rows[7];
        table.Grid.SelectedItem = table.Rows[3];
        table.Fill(i => new Row(i), 0);
        table.Fill(i => new Row(i));
        Assert.Equal(3, table.Selected);
    });

    [Fact]
    public void TheFirstRowPickedByTheProgramReplacesTheOldChoice() => OnUiThread(() =>
    {
        var table = new Table(i => new Row(i));
        table.Grid.SelectedItem = table.Rows[3];
        table.Grid.SelectedItem = table.Rows[0];
        table.Fill(i => new Row(i));
        Assert.Equal(0, table.Selected);
    });

    [Fact]
    public void ADeselectionByTheProgramIsRespected() => OnUiThread(() =>
    {
        var table = new Table(i => new Row(i));
        table.Grid.SelectedItem = table.Rows[3];
        table.Grid.SelectedItem = null;
        table.Fill(i => new Row(i));
        Assert.Null(table.Selected);
    });

    [Fact]
    public void ANewRecordingForgetsThePickedRow() => OnUiThread(() =>
    {
        var table = new Table(i => new Row(i));
        table.Grid.SelectedItem = table.Rows[3];
        KeepSelectedRow.NewRecording();
        table.Fill(i => new Row(i));
        Assert.Null(table.Selected);
    });

    [Fact]
    public void ARowWithoutIdentityIsNeverGuessedByPosition() => OnUiThread(() =>
    {
        var table = new Table(_ => new object());
        table.Grid.SelectedItem = table.Rows[3];
        table.Fill(_ => new object());
        Assert.Null(table.Grid.SelectedItem);
    });

    [Fact]
    public void TheWheelWithCtrlOrShiftStaysWhereItIs()
    {
        Assert.True(WheelForwarding.PassesOn(ModifierKeys.None));
        Assert.False(WheelForwarding.PassesOn(ModifierKeys.Control));
        Assert.False(WheelForwarding.PassesOn(ModifierKeys.Shift));
    }

    [Fact]
    public void APageAsHighAsItsViewportLeavesRoomForItsMargin()
    {
        var converter = new AtLeastConverter();
        Assert.Equal(872d, converter.Convert(900d, typeof(double), "620", CultureInfo.InvariantCulture));
        Assert.Equal(620d, converter.Convert(500d, typeof(double), "620", CultureInfo.InvariantCulture));
    }
}
