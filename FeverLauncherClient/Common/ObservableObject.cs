using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace FeverLauncherClient.Common
{
    /// <summary>
    /// Minimal <see cref="INotifyPropertyChanged"/> implementation used by the
    /// view models and by the services that expose state to the UI.
    /// </summary>
    public abstract class ObservableObject : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
            {
                return false;
            }

            field = value;
            OnPropertyChanged(propertyName);
            return true;
        }

        protected void OnPropertyChanged([CallerMemberName] string propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
