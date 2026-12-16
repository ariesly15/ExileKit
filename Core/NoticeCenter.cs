using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using CommunityToolkit.Mvvm.Input;

namespace ExileKit.Core
{
    /// <summary>通知级别。决定色点颜色，以及是否进入通知抽屉（info 只飘过，success / warning / error 留档）。</summary>
    public enum NoticeLevel { Info, Success, Warning, Error }

    /// <summary>一条通知。标题进状态条，详情进抽屉；两者都可空。</summary>
    public sealed class NoticeItem : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        public NoticeItem(NoticeLevel level, string title, string detail, string actionText, ICommand action)
        {
            Level = level;
            Title = title ?? "";
            Detail = detail ?? "";
            ActionText = actionText ?? "";
            Action = action;
            Time = DateTime.Now;
        }

        public NoticeLevel Level { get; }

        public string Title { get; }

        public string Detail { get; }

        public string ActionText { get; }

        public ICommand Action { get; }

        public DateTime Time { get; }

        /// <summary>留档级别：success / warning / error 进抽屉；info 属于纯过程提示，只飘一次。</summary>
        public bool IsArchived => Level != NoticeLevel.Info;

        /// <summary>常驻级别：warning / error 在通知条上不随轮播消失（success 仍按 4 秒收起，但已进抽屉）。</summary>
        public bool IsPersistent => Level == NoticeLevel.Warning || Level == NoticeLevel.Error;

        public string TimeText => Time.ToString("HH:mm:ss");

        // 视图需要的可见性 / 画刷都做成属性，XAML 里就不必再挂转换器（与 BeastVm.TintBrush 同一套做法）
        public Visibility DetailVisibility
            => string.IsNullOrEmpty(Detail) ? Visibility.Collapsed : Visibility.Visible;

        public Visibility ActionVisibility
            => Action != null && !string.IsNullOrEmpty(ActionText) ? Visibility.Visible : Visibility.Collapsed;

        public Brush DotBrush => NoticeCenter.LevelBrush(Level);

        public double ReadOpacity => _isRead ? 0.55 : 1.0;

        bool _isRead;

        public bool IsRead
        {
            get => _isRead;
            set
            {
                if (_isRead == value) return;
                _isRead = value;
                Raise(nameof(IsRead));
                Raise(nameof(ReadOpacity));
            }
        }

        /// <summary>主题切换后重发颜色通知（浅/深两套色值）。</summary>
        public void RefreshTheme() => Raise(nameof(DotBrush));

        void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>
    /// 全局通知中心。UI 无关，只存数据 + 派发事件；底部状态条与通知抽屉都订阅它。
    /// success / warning / error 进 <see cref="Items"/>（抽屉留档），info 只广播一次给状态条飘过。
    /// </summary>
    public static class NoticeCenter
    {
        public const int MaxItems = 100;

        static readonly ObservableCollection<NoticeItem> _items = new ObservableCollection<NoticeItem>();

        /// <summary>留档的通知（success / warning / error），倒序，最新在前。</summary>
        public static ObservableCollection<NoticeItem> Items => _items;

        /// <summary>每投递一条就广播一次（含不入档的 info）。</summary>
        public static event Action<NoticeItem> Posted;

        /// <summary>未读数 / 列表内容发生变化。</summary>
        public static event Action Changed;

        public static int UnreadCount
        {
            get
            {
                int n = 0;
                foreach (var i in _items) if (!i.IsRead) n++;
                return n;
            }
        }

        /// <summary>投递一条通知。空文案直接忽略，返回 null。</summary>
        public static NoticeItem Post(NoticeLevel level, string text, string detail = null,
                                     string actionText = null, Action action = null)
        {
            if (string.IsNullOrWhiteSpace(text) && string.IsNullOrWhiteSpace(detail)) return null;

            ICommand cmd = action == null ? null : new RelayCommand(action);
            var item = new NoticeItem(level, text, detail, actionText, cmd);

            if (item.IsArchived)
            {
                _items.Insert(0, item);                       // 最新在前
                while (_items.Count > MaxItems) _items.RemoveAt(_items.Count - 1);
            }

            Posted?.Invoke(item);
            Changed?.Invoke();
            return item;
        }

        public static void MarkAllRead()
        {
            bool any = false;
            foreach (var i in _items)
                if (!i.IsRead) { i.IsRead = true; any = true; }
            if (any) Changed?.Invoke();
        }

        public static void Clear()
        {
            if (_items.Count == 0) return;
            _items.Clear();
            Changed?.Invoke();
        }

        /// <summary>主题换了：所有条目重取色点（浅/深两套）。</summary>
        public static void MarkThemeChanged()
        {
            foreach (var i in _items) i.RefreshTheme();
        }

        /// <summary>级别色。与 ResultVm 的成功 / 失败 / 警告同一组色值，深色下换成更亮的一版。</summary>
        public static Brush LevelBrush(NoticeLevel level)
        {
            bool dark = Utils.ThemePalette.IsDark;
            Color c;
            switch (level)
            {
                case NoticeLevel.Success: c = dark ? Rgb(0x3D, 0xD6, 0x8C) : Rgb(0x16, 0xA3, 0x4A); break;
                case NoticeLevel.Warning: c = dark ? Rgb(0xE9, 0xA2, 0x3B) : Rgb(0xD9, 0x7A, 0x1F); break;
                case NoticeLevel.Error: c = dark ? Rgb(0xF8, 0x71, 0x71) : Rgb(0xC6, 0x28, 0x28); break;
                // 流放主题下信息色跟着主色走暖铜，别在煤黑底上留一点冷蓝
                default: c = Utils.ThemePalette.IsExile ? Rgb(0xE8, 0xA4, 0x5C)
                                                        : dark ? Rgb(0x7A, 0xA7, 0xF8) : Rgb(0x25, 0x63, 0xEB); break;
            }
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        static Color Rgb(byte r, byte g, byte b) => Color.FromRgb(r, g, b);
    }
}
