using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace ExileKit
{
    partial class MainWindow
    {
        // 代码级收纳配置：要收进「更多」的卡片只在这里列一次。
        // 调整为别的 x:Name 即可改收纳范围；Pending 用于在该链接上显示隐藏卡片的待应用数。
        static readonly (string Card, Func<CardPendingState, bool> Pending)[] OverflowCards =
        [
            (nameof(CardMud), s => s.Mud),
            (nameof(CardSkillBlock), s => s.Skill),
            (nameof(CardSpectre), s => s.Spectre),
        ];

        int _moreScrollTicket;   // 快速连点时只让最后一次的滚动位置恢复生效

        /// <summary>启动时把配置中的卡片从首页主体移到「更多」面板（同一 Window namescope，事件与绑定不变）。</summary>
        void InitializeOverflow()
        {
            foreach (var (cardName, _) in OverflowCards)
            {
                if (FindName(cardName) is not FrameworkElement card) continue;
                if (card.Parent is Panel parent) parent.Children.Remove(card);
                card.Margin = new Thickness(0, 10, 0, 0);
                MoreCards.Children.Add(card);
            }
            UpdateMoreLabel(null);
        }

        void BtnMore_Click(object sender, RoutedEventArgs e)
        {
            bool open = MoreCards.Visibility != Visibility.Visible;
            double offset = GraphicsPage.VerticalOffset;
            int ticket = ++_moreScrollTicket;

            MoreCards.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            SyncMoreChevron(open);

            // 内联展开只增加下方内容；布局完成后把滚动位置放回原处，已有内容不会被顶走。
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (ticket != _moreScrollTicket) return;
                GraphicsPage.UpdateLayout();
                GraphicsPage.ScrollToVerticalOffset(offset);
            }), DispatcherPriority.Loaded);
        }

        void SyncMoreChevron(bool open)
        {
            // 换 Data 而不是旋转 RenderTransform：旋转在 WPF 里经常不触发重绘
            MoreChevron.Data = Geometry.Parse(
                open ? "M 1 2.5 L 4 5.5 L 7 2.5" : "M 2.5 1 L 5.5 4 L 2.5 7");
            BtnMore.ToolTip = open ? "收起更多补丁" : "展开更多补丁";
        }

        /// <summary>隐藏卡片有未应用改动时，链接上直接显示数量，避免用户以为没有待办。</summary>
        void UpdateMoreLabel(CardPendingState pending)
        {
            int count = 0;
            if (pending != null)
            {
                foreach (var (_, isPending) in OverflowCards)
                    if (isPending(pending)) count++;
            }
            MoreLabel.Text = count > 0 ? $"更多 · {count} 项待应用" : "更多";
        }
    }
}
