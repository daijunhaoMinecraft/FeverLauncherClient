using System;
using System.Collections.Generic;
using System.Windows;
using FeverLauncherClient.Common;

namespace FeverLauncherClient.Services
{
    public sealed class NavigatedEventArgs : EventArgs
    {
        public NavigatedEventArgs(string key, object view)
        {
            Key = key;
            View = view;
        }

        public string Key { get; }

        public object View { get; }
    }

    public interface INavigationService
    {
        string CurrentKey { get; }

        object CurrentView { get; }

        event EventHandler<NavigatedEventArgs> Navigated;

        bool Navigate(string key);
    }

    /// <summary>
    /// Keeps one lazily created view per route and exposes the active view so
    /// the shell can bind it into the NavigationView content area.
    /// </summary>
    public sealed class NavigationService : ObservableObject, INavigationService
    {
        private readonly Dictionary<string, Func<FrameworkElement>> _factories;
        private readonly Dictionary<string, FrameworkElement> _views;
        private object _currentView;
        private string _currentKey;

        public NavigationService()
        {
            _factories = new Dictionary<string, Func<FrameworkElement>>(StringComparer.Ordinal);
            _views = new Dictionary<string, FrameworkElement>(StringComparer.Ordinal);
        }

        public string CurrentKey
        {
            get { return _currentKey; }
        }

        public object CurrentView
        {
            get { return _currentView; }
        }

        public event EventHandler<NavigatedEventArgs> Navigated;

        public void Register(string key, Func<FrameworkElement> factory)
        {
            if (string.IsNullOrEmpty(key))
            {
                throw new ArgumentException("A route key is required.", nameof(key));
            }

            if (factory == null)
            {
                throw new ArgumentNullException(nameof(factory));
            }

            _factories[key] = factory;
        }

        public bool Navigate(string key)
        {
            Func<FrameworkElement> factory;
            if (string.IsNullOrEmpty(key) || !_factories.TryGetValue(key, out factory))
            {
                return false;
            }

            if (string.Equals(_currentKey, key, StringComparison.Ordinal))
            {
                return false;
            }

            FrameworkElement view;
            if (!_views.TryGetValue(key, out view))
            {
                view = factory();
                if (view == null)
                {
                    return false;
                }

                _views[key] = view;
            }

            _currentKey = key;
            _currentView = view;

            OnPropertyChanged(nameof(CurrentKey));
            OnPropertyChanged(nameof(CurrentView));

            Navigated?.Invoke(this, new NavigatedEventArgs(key, view));
            return true;
        }
    }
}
