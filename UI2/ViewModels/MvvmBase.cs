using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace ConvenientToolbox.UI2.ViewModels
{
    /// <summary>
    /// 极简 MVVM 基类：只做两件事 —— 属性变更通知、命令封装。
    ///
    /// 【为什么不用现成框架】插件是 net48 + 老式 csproj，引一个 MVVM 框架要带进来一堆依赖，
    /// 万一在 SolidWorks 的加载上下文里解析失败，排查成本比省下的代码高得多。
    /// </summary>
    public abstract class ObservableObject : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected void Raise([CallerMemberName] string name = null)
        {
            PropertyChangedEventHandler h = PropertyChanged;
            if (h != null) h(this, new PropertyChangedEventArgs(name));
        }

        protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (Equals(field, value)) return false;
            field = value;
            Raise(name);
            return true;
        }
    }

    /// <summary>命令：把「点一下干什么」包成可绑定的对象，顺带处理"能不能点"</summary>
    public sealed class RelayCommand : ICommand
    {
        private readonly Action<object> _run;
        private readonly Func<object, bool> _can;

        public RelayCommand(Action run) : this(delegate { run(); }, (Func<object, bool>)null) { }

        public RelayCommand(Action run, Func<bool> can) : this(
            delegate { run(); },
            can == null ? (Func<object, bool>)null : delegate { return can(); })
        { }

        public RelayCommand(Action<object> run, Func<object, bool> can)
        {
            _run = run;
            _can = can;
        }

        public event EventHandler CanExecuteChanged;

        public bool CanExecute(object parameter)
        {
            return _can == null ? true : _can(parameter);
        }

        public void Execute(object parameter)
        {
            if (_run != null) _run(parameter);
        }

        /// <summary>状态变了要主动喊一声，否则按钮会一直停在旧的可点状态</summary>
        public void Refresh()
        {
            EventHandler h = CanExecuteChanged;
            if (h != null) h(this, EventArgs.Empty);
        }
    }
}

namespace ConvenientToolbox.UI2.ViewModels
{
    /// <summary>
    /// true → Visible，false → Collapsed。
    ///
    /// 【为什么自己写】WPF 自带 BooleanToVisibilityConverter 会给出 Hidden，
    /// Hidden 的元素仍然占布局位置，按钮"消失"了却留个空档，看着像界面坏了。
    /// </summary>
    public class BoolToVisibility : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, System.Type targetType, object parameter,
                              System.Globalization.CultureInfo culture)
        {
            bool b = value is bool && (bool)value;
            return b ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
        }

        public object ConvertBack(object value, System.Type targetType, object parameter,
                                  System.Globalization.CultureInfo culture)
        {
            return value is System.Windows.Visibility && (System.Windows.Visibility)value == System.Windows.Visibility.Visible;
        }
    }
}
