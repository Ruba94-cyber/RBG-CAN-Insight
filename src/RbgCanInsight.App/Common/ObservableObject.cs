using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace RbgCanInsight.App.Common;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Announces a new list of choices together with its selected position. The position is cleared first:
    /// a drop-down list whose items change under a selection keeps the position but shows a blank text.</summary>
    protected void RaiseChoices(ref int index, int chosen, string choicesName, string indexName)
    {
        index = -1;
        OnPropertyChanged(indexName);
        OnPropertyChanged(choicesName);
        index = chosen;
        OnPropertyChanged(indexName);
    }

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }
}
