using System;
using System.ComponentModel;
using System.Windows.Input;

namespace CpaManager
{
    internal abstract class ViewModelBase : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected void Notify(string property)
        {
            var changed = PropertyChanged;
            if (changed != null) changed(this, new PropertyChangedEventArgs(property));
        }
    }

    internal sealed class RelayCommand : ICommand
    {
        private readonly Action _execute;
        private readonly Func<bool> _canExecute;

        public RelayCommand(Action execute, Func<bool> canExecute)
        {
            _execute = execute;
            _canExecute = canExecute;
        }

        public event EventHandler CanExecuteChanged;

        public bool CanExecute(object parameter) { return _canExecute(); }

        public void Execute(object parameter)
        {
            if (CanExecute(parameter)) _execute();
        }

        public void Refresh()
        {
            var changed = CanExecuteChanged;
            if (changed != null) changed(this, EventArgs.Empty);
        }
    }
}
