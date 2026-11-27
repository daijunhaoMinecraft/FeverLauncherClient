using FeverLauncherClient.Common;

namespace FeverLauncherClient.Models
{
    public sealed class GameAccount : ObservableObject
    {
        private string _name;
        private string _accountType;
        private string _uuid;
        private bool _isCurrent;

        public GameAccount(string name, string accountType, string uuid, bool isCurrent = false)
        {
            _name = name;
            _accountType = accountType;
            _uuid = uuid;
            _isCurrent = isCurrent;
        }

        public string Name
        {
            get { return _name; }
            set
            {
                if (SetProperty(ref _name, value))
                {
                    OnPropertyChanged(nameof(Initial));
                }
            }
        }

        public string AccountType
        {
            get { return _accountType; }
            set { SetProperty(ref _accountType, value); }
        }

        public string Uuid
        {
            get { return _uuid; }
            set { SetProperty(ref _uuid, value); }
        }

        public bool IsCurrent
        {
            get { return _isCurrent; }
            set
            {
                if (SetProperty(ref _isCurrent, value))
                {
                    OnPropertyChanged(nameof(IsNotCurrent));
                }
            }
        }

        public bool IsNotCurrent
        {
            get { return !_isCurrent; }
        }

        public string Initial
        {
            get { return string.IsNullOrEmpty(_name) ? "?" : _name.Substring(0, 1).ToUpperInvariant(); }
        }
    }
}
