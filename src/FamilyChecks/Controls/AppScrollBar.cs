using System.Collections;
using System.ComponentModel;
using System.Collections.Specialized;
using System.Runtime.CompilerServices;
#if ANDROID
using AndroidX.RecyclerView.Widget;
#endif

namespace FamilyChecks.Controls;

/// <summary>Reusable draggable vertical scrollbar for a CollectionView or ScrollView.</summary>
public sealed class AppScrollBar : ContentView
{
    public static readonly BindableProperty ScrollTargetProperty = BindableProperty.Create(
        nameof(ScrollTarget), typeof(View), typeof(AppScrollBar), null,
        propertyChanged: (view, _, _) => ((AppScrollBar)view).Retarget());
    public static readonly BindableProperty BarWidthProperty = BindableProperty.Create(
        nameof(BarWidth), typeof(double), typeof(AppScrollBar), 12d,
        propertyChanged: (view, _, _) => ((AppScrollBar)view).QueueUpdate());
    public static readonly BindableProperty GutterProperty = BindableProperty.Create(
        nameof(Gutter), typeof(double), typeof(AppScrollBar), 6d,
        propertyChanged: (view, _, _) => ((AppScrollBar)view).QueueUpdate());
    private readonly AbsoluteLayout _thumbLayer = new();
    private readonly Grid _surface;
    private readonly Border _thumb;
    private View? _attachedTarget;
    private View? _metricsTarget;
    private double _range, _extent, _offset, _thumbTop, _thumbHeight, _dragTop;
    private int _itemCount;
    private bool _updateQueued;
    private INotifyCollectionChanged? _observedItems;
#if ANDROID
    private RecyclerView? _recycler;
    private NativeScrollListener? _nativeListener;
    private RecyclerView.Adapter? _adapter;
    private NativeDataObserver? _dataObserver;
    private Android.Views.ViewTreeObserver? _pendingDrawObserver;
    private NativePreDrawListener? _pendingDrawListener;
    private bool _nativeScrollbarEnabled;
    private NativeLayoutListener? _layoutListener;
    private NativeChildAttachListener? _childAttachListener;
    private bool _measureRefreshQueued;
    private sealed class ViewportWidthStamp(int width) { public int Width = width; }
    private readonly ConditionalWeakTable<Android.Views.View, ViewportWidthStamp> _cellWidths = new();
#endif

    public View? ScrollTarget { get => (View?)GetValue(ScrollTargetProperty); set => SetValue(ScrollTargetProperty, value); }
    public double BarWidth { get => (double)GetValue(BarWidthProperty); set => SetValue(BarWidthProperty, value); }
    public double Gutter { get => (double)GetValue(GutterProperty); set => SetValue(GutterProperty, value); }

    public AppScrollBar()
    {
        var resources = Application.Current!.Resources;
        Style = (Style)resources["AppScrollBarStyle"];
        _thumbLayer.Style = (Style)resources["ScrollThumbViewportStyle"];
        _thumb = new Border { Style = (Style)resources["ScrollThumbStyle"], IsVisible = false };
        _thumbLayer.Children.Add(_thumb);
        _surface = new Grid
        {
            IsClippedToBounds = true, IsVisible = false,
            Children = { new Border { Style = (Style)resources["ScrollTrackStyle"], InputTransparent = true }, _thumbLayer }
        };
        Content = _surface;
        var pan = new PanGestureRecognizer();
        pan.PanUpdated += OnPan;
        GestureRecognizers.Add(pan);
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, e) => { if (e.GetPosition(_thumbLayer) is { } point) ScrollToThumb(point.Y - _thumbHeight / 2); };
        GestureRecognizers.Add(tap);
        SemanticProperties.SetDescription(this, "Полоса прокрутки");
        Loaded += (_, _) => Retarget();
        Unloaded += (_, _) => Detach();
        SizeChanged += (_, _) => QueueUpdate();
        _thumbLayer.SizeChanged += (_, _) => QueueUpdate();
    }

    private void Retarget()
    {
        Detach();
        if (!ReferenceEquals(_metricsTarget, ScrollTarget))
        {
            _metricsTarget = ScrollTarget;
            SetScrollVisibility(false);
        }
        if (!IsLoaded || ScrollTarget is not { } target) return;
        _attachedTarget = target;
        _offset = _range = _extent = 0;
        target.HandlerChanged += OnTargetHandlerChanged;
        target.SizeChanged += OnTargetSizeChanged;
        target.PropertyChanged += OnTargetPropertyChanged;
        if (target is CollectionView collection) collection.Scrolled += OnCollectionScrolled;
        if (target is ScrollView scroll) scroll.Scrolled += OnScrollViewScrolled;
        ObserveItems();
        AttachNative();
        UpdateAfterLayout();
    }

    private void Detach()
    {
        DetachNative();
        if (_observedItems is not null) _observedItems.CollectionChanged -= OnItemsChanged;
        _observedItems = null;
        if (_attachedTarget is not { } target) return;
        target.HandlerChanged -= OnTargetHandlerChanged;
        target.SizeChanged -= OnTargetSizeChanged;
        target.PropertyChanged -= OnTargetPropertyChanged;
        if (target is CollectionView collection) collection.Scrolled -= OnCollectionScrolled;
        if (target is ScrollView scroll) scroll.Scrolled -= OnScrollViewScrolled;
        _attachedTarget = null;
    }

    private void OnTargetHandlerChanged(object? sender, EventArgs e) { AttachNative(); UpdateAfterLayout(); }
    private void OnTargetSizeChanged(object? sender, EventArgs e) => UpdateAfterLayout();
    public void Refresh() => UpdateAfterLayout();
    private void OnTargetPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == "ItemsSource") { ObserveItems(); UpdateAfterLayout(); }
        else if (e.PropertyName is "ContentSize" or "IsVisible") UpdateAfterLayout();
    }
    private void ObserveItems()
    {
        if (_observedItems is not null) _observedItems.CollectionChanged -= OnItemsChanged;
        _observedItems = (_attachedTarget as CollectionView)?.ItemsSource as INotifyCollectionChanged;
        if (_observedItems is not null) _observedItems.CollectionChanged += OnItemsChanged;
        CountItems();
    }
    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) { CountItems(); UpdateAfterLayout(); }
    private void CountItems() => _itemCount = (_attachedTarget as CollectionView)?.ItemsSource switch
    {
        ICollection collection => collection.Count,
        IEnumerable items => items.Cast<object>().Count(),
        _ => 0
    };
    private void OnScrollViewScrolled(object? sender, ScrolledEventArgs e) => QueueUpdate();
    private void OnCollectionScrolled(object? sender, ItemsViewScrolledEventArgs e)
    {
        _offset = Math.Max(0, e.VerticalOffset);
        var visible = Math.Max(1, e.LastVisibleItemIndex - e.FirstVisibleItemIndex + 1);
        _extent = Math.Max(0, _attachedTarget?.Height ?? 0);
        _range = Math.Max(_extent, _itemCount * _extent / visible);
        QueueUpdate();
    }

    private void QueueUpdate()
    {
        if (_updateQueued || !IsLoaded) return;
        _updateQueued = true;
        Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(16), () =>
        {
            _updateQueued = false;
            if (IsLoaded && _attachedTarget is not null) UpdateMetrics();
        });
    }

    private void UpdateAfterLayout()
    {
#if ANDROID
        if (_recycler is { } recycler)
        {
            ObserveAdapter();
            // Listen for one completed layout only after a data/viewport change.
            // Updating our own thumb never subscribes to another global layout event.
            if (_pendingDrawListener is null && recycler.ViewTreeObserver is { IsAlive: true } observer)
            {
                _pendingDrawObserver = observer;
                _pendingDrawListener = new NativePreDrawListener(() =>
                {
                    RemovePendingDraw();
                    ObserveAdapter();
                    QueueUpdate();
                });
                observer.AddOnPreDrawListener(_pendingDrawListener);
            }
        }
#endif
        QueueUpdate();
    }

    private void UpdateMetrics()
    {
        bool? nativeCanScroll = null;
        if (_attachedTarget?.IsVisible != true) _range = _extent = _offset = 0;
        else if (_attachedTarget is ScrollView scroll)
        {
            _range = scroll.ContentSize.Height; _extent = scroll.Height; _offset = scroll.ScrollY;
        }
#if ANDROID
        else if (_recycler is { } recycler)
        {
            if (recycler.IsComputingLayout || recycler.HasPendingAdapterUpdates)
            {
                UpdateAfterLayout();
                return;
            }
            ObserveAdapter();
            _range = recycler.ComputeVerticalScrollRange();
            _extent = recycler.ComputeVerticalScrollExtent();
            _offset = recycler.ComputeVerticalScrollOffset();
            nativeCanScroll = _itemCount > 0 && (recycler.CanScrollVertically(-1) || recycler.CanScrollVertically(1));
        }
#endif
        var canScroll = nativeCanScroll ?? (_range > _extent && _extent > 0);
        SetScrollVisibility(canScroll);
        var height = Math.Max(0, _thumbLayer.Height);
        var showThumb = canScroll && height > 0 && _range > _extent && _extent > 0;
        if (_thumb.IsVisible != showThumb) _thumb.IsVisible = showThumb;
        if (!_thumb.IsVisible) return;
        _thumbHeight = Math.Clamp(height * _extent / _range, Math.Min(32, height), height);
        _thumbTop = Math.Clamp(_offset / (_range - _extent), 0, 1) * (height - _thumbHeight);
        var thumbWidth = Math.Max(0, Math.Min(Width, _thumb.WidthRequest));
        var bounds = new Rect((Width - thumbWidth) / 2, _thumbTop, thumbWidth, _thumbHeight);
        if (!bounds.Equals(AbsoluteLayout.GetLayoutBounds(_thumb))) AbsoluteLayout.SetLayoutBounds(_thumb, bounds);
    }

    private void SetScrollVisibility(bool canScroll)
    {
        var width = canScroll ? BarWidth : 0;
        var margin = canScroll ? new Thickness(Gutter, 0, 0, 0) : Thickness.Zero;
        if (WidthRequest != width) WidthRequest = width;
        if (Margin != margin) Margin = margin;
        if (_surface.IsVisible != canScroll) _surface.IsVisible = canScroll;
        if (InputTransparent != !canScroll) InputTransparent = !canScroll;
        var description = canScroll ? "Полоса прокрутки" : "";
        if (SemanticProperties.GetDescription(this) != description) SemanticProperties.SetDescription(this, description);
        if (!canScroll && _thumb.IsVisible) _thumb.IsVisible = false;
    }

    private void OnPan(object? sender, PanUpdatedEventArgs e)
    {
        if (e.StatusType == GestureStatus.Started) _dragTop = _thumbTop;
        else if (e.StatusType == GestureStatus.Running) ScrollToThumb(_dragTop + e.TotalY);
    }

    private async void ScrollToThumb(double top)
    {
        var travel = _thumbLayer.Height - _thumbHeight;
        if (travel <= 0 || _range <= _extent) return;
        var fraction = Math.Clamp(top / travel, 0, 1);
        try
        {
#if ANDROID
            if (_recycler is { } recycler)
            {
                recycler.ScrollBy(0, (int)Math.Round(fraction * (_range - _extent) - _offset));
                QueueUpdate();
                return;
            }
#endif
            if (_attachedTarget is ScrollView scroll) await scroll.ScrollToAsync(0, fraction * (_range - _extent), false);
            else if (_attachedTarget is CollectionView collection && _itemCount > 0)
                collection.ScrollTo((int)Math.Round(fraction * (_itemCount - 1)), position: ScrollToPosition.Start, animate: false);
        }
        catch (ObjectDisposedException) { /* The target may disappear during a drag. */ }
        catch (InvalidOperationException) { /* A replaced item source may not have laid out yet. */ }
    }

    private void AttachNative()
    {
        DetachNative();
#if ANDROID
        if (_attachedTarget?.Handler?.PlatformView is not RecyclerView recycler) return;
        _recycler = recycler;
        _nativeScrollbarEnabled = recycler.VerticalScrollBarEnabled;
        recycler.VerticalScrollBarEnabled = false;
        _nativeListener = new NativeScrollListener(QueueUpdate);
        recycler.AddOnScrollListener(_nativeListener);
        _dataObserver = new NativeDataObserver(UpdateAfterLayout);
        _layoutListener = new NativeLayoutListener(widthChanged =>
        {
            if (widthChanged) QueueCellMeasureRefresh();
            UpdateAfterLayout();
        });
        recycler.AddOnLayoutChangeListener(_layoutListener);
        _childAttachListener = new NativeChildAttachListener(view =>
        {
            var stamp = _cellWidths.GetValue(view, _ => new ViewportWidthStamp(recycler.Width));
            if (stamp.Width == recycler.Width) return;
            stamp.Width = recycler.Width;
            view.ForceLayout();
        });
        recycler.AddOnChildAttachStateChangeListener(_childAttachListener);
        ObserveAdapter();
        QueueCellMeasureRefresh();
#endif
    }

    private void DetachNative()
    {
#if ANDROID
        RemovePendingDraw();
        if (_adapter is { } adapter && adapter.Handle != IntPtr.Zero && _dataObserver is not null)
            adapter.UnregisterAdapterDataObserver(_dataObserver);
        if (_recycler is { } recycler && recycler.Handle != IntPtr.Zero)
        {
            if (_nativeListener is not null) recycler.RemoveOnScrollListener(_nativeListener);
            if (_layoutListener is not null) recycler.RemoveOnLayoutChangeListener(_layoutListener);
            if (_childAttachListener is not null) recycler.RemoveOnChildAttachStateChangeListener(_childAttachListener);
            recycler.VerticalScrollBarEnabled = _nativeScrollbarEnabled;
        }
        _nativeListener?.Dispose();
        _dataObserver?.Dispose();
        _layoutListener?.Dispose(); _childAttachListener?.Dispose();
        _layoutListener = null; _childAttachListener = null; _measureRefreshQueued = false;
        _nativeListener = null; _dataObserver = null; _adapter = null; _recycler = null;
#endif
    }
#if ANDROID
    private void QueueCellMeasureRefresh()
    {
        if (_measureRefreshQueued || _recycler is not { } recycler) return;
        _measureRefreshQueued = true;
        recycler.Post(() =>
        {
            if (!ReferenceEquals(_recycler, recycler) || recycler.Handle == IntPtr.Zero) return;
            _measureRefreshQueued = false;
            // RecyclerView can accept an old AT_MOST child width after the viewport grows.
            // Remeasure every attached holder together; later recycled holders are forced below.
            for (var index = 0; index < recycler.ChildCount; index++)
            {
                if (recycler.GetChildAt(index) is not { } child) continue;
                _cellWidths.GetValue(child, _ => new ViewportWidthStamp(recycler.Width)).Width = recycler.Width;
                child.ForceLayout();
            }
            recycler.RequestLayout();
            UpdateAfterLayout();
        });
    }

    private sealed class NativeLayoutListener(Action<bool> changed) : Java.Lang.Object, Android.Views.View.IOnLayoutChangeListener
    {
        public void OnLayoutChange(Android.Views.View? view, int left, int top, int right, int bottom,
            int oldLeft, int oldTop, int oldRight, int oldBottom) => changed(right - left != oldRight - oldLeft);
    }
    private sealed class NativeChildAttachListener(Action<Android.Views.View> attached) : Java.Lang.Object, RecyclerView.IOnChildAttachStateChangeListener
    {
        public void OnChildViewAttachedToWindow(Android.Views.View view) => attached(view);
        public void OnChildViewDetachedFromWindow(Android.Views.View view) { }
    }
    private void ObserveAdapter()
    {
        var adapter = _recycler?.GetAdapter();
        if (ReferenceEquals(adapter, _adapter) || _dataObserver is null) return;
        if (_adapter is { } previous && previous.Handle != IntPtr.Zero) previous.UnregisterAdapterDataObserver(_dataObserver);
        _adapter = adapter;
        _adapter?.RegisterAdapterDataObserver(_dataObserver);
    }
    private void RemovePendingDraw()
    {
        if (_pendingDrawObserver is { } observer && observer.Handle != IntPtr.Zero && observer.IsAlive && _pendingDrawListener is not null)
            observer.RemoveOnPreDrawListener(_pendingDrawListener);
        _pendingDrawListener?.Dispose();
        _pendingDrawListener = null; _pendingDrawObserver = null;
    }
    private sealed class NativePreDrawListener(Action ready) : Java.Lang.Object, Android.Views.ViewTreeObserver.IOnPreDrawListener
    {
        public bool OnPreDraw() { ready(); return true; }
    }
    private sealed class NativeDataObserver(Action changed) : RecyclerView.AdapterDataObserver
    {
        public override void OnChanged() => changed();
        public override void OnItemRangeChanged(int positionStart, int itemCount) => changed();
        public override void OnItemRangeChanged(int positionStart, int itemCount, Java.Lang.Object? payload) => changed();
        public override void OnItemRangeInserted(int positionStart, int itemCount) => changed();
        public override void OnItemRangeRemoved(int positionStart, int itemCount) => changed();
        public override void OnItemRangeMoved(int fromPosition, int toPosition, int itemCount) => changed();
    }
    private sealed class NativeScrollListener(Action changed) : RecyclerView.OnScrollListener
    {
        public override void OnScrolled(RecyclerView recyclerView, int dx, int dy) => changed();
    }
#endif
}
