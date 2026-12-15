// OneUp Evaluation profile. No entry orders. Startup arms protection only after observing a flat position for the chart contract.
// Local OCO is not an offline/server guarantee. Live writes require a separate user opt-in.
using System;
using System.Linq;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Automation;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.Gui.Chart;
using NinjaTrader.Gui.Tools;
using NinjaTrader.NinjaScript;
using MNQProtection;

namespace NinjaTrader.NinjaScript.Indicators
{
 public class MNQProtectionPanel : Indicator
 {
  readonly object sync=new object();
  static readonly HashSet<string> owners=new HashSet<string>();
  static readonly object apiPanelsLock=new object();
  static readonly List<WeakReference> apiPanels=new List<WeakReference>();
  DateTime apiQuoteTime=DateTime.MinValue;
  public static Dictionary<string,object> SimApiPanel(string instrument,bool arm)
  {
   WeakReference[] refs;lock(apiPanelsLock)refs=apiPanels.ToArray();
   foreach(var wr in refs){var p=wr.Target as MNQProtectionPanel;if(p==null)continue;lock(p.sync)
   {
    if(p.stopped||p.selected==null||p.selected.Name!="Sim101"||p.Instrument==null||p.Instrument.FullName!=instrument)continue;
    if(arm){if(!p.Connected()||!p.Acquire())throw new InvalidOperationException("SIM protection unavailable");p.automatic=true;p.startupPending=false;p.reconcilePending=true;p.reconcileAfter=DateTime.UtcNow;}
    return new Dictionary<string,object>{{"found",true},{"armed",p.automatic},{"connected",p.Connected()},{"riskBudget",p.RiskBudget},{"roundTripCommission",p.ContractCommission},{"bid",p.bid},{"ask",p.ask},{"last",p.last},{"quoteAgeMs",(DateTime.UtcNow-p.apiQuoteTime).TotalMilliseconds}};
   }}
   return new Dictionary<string,object>{{"found",false},{"armed",false}};
  }
  Account selected;AccountSelector selector;Border panel;TextBlock accountText,summary,stateText,levelsText;
  Button autoButton,manualButton,beButton,pickStopButton,pickTargetButton,breakoutButton,runnerButton;
  DispatcherTimer timer;ChartScale priceScale;
  bool initialViewPending=true,viewErrorShown;
  const int RightChartMargin=24,MaxFutureSlots=5;
  const double CompactBarWidth=3;
  const float CompactBarDistance=10,MinimumBarDistance=4;
  Order stop,target;string group="",lease="",message="Выберите счёт в Chart Trader";
  bool automatic,manualTracking,stopped,writing,closing,startupPending;int pick,knownDirection,managedDirection;double plannedStop,plannedTarget;bool hasStop,hasTarget;
  const int BreakoutBufferTicks=2;
  volatile bool breakoutEnabled;
  bool breakoutPosition,breakoutChangeFailed,breakoutClosed,ocoPicking;
  int ocoPickQuantity,ocoPickDirection;
  double breakoutBid,breakoutAsk;
  double? breakoutAttemptedPrice;
  DateTime breakoutBidAt,breakoutAskAt;
  volatile bool runnerArmed,runnerPosition;
  bool runnerFault,runnerMoveSent;
  int? runnerExpectedQuantity;
  Order runnerStop;
  sealed class RunnerBracket {public Order Stop,Target;public bool Reducing;}
  readonly List<RunnerBracket> runnerBrackets=new List<RunnerBracket>();
  sealed class RunnerHandoff
  {
   public Order Stop,Target;
   public int StepQuantity;
   public bool TargetSent,StopSent;
   public DateTime Deadline;
  }
  RunnerHandoff runnerHandoff;
  sealed class BreakevenMove
  {
   public Order Stop;
   public Order[] ExtraStops;
   public int Direction, Quantity, Total;
   public double Price, Limit;
   public double? ManualPrice;
    public bool ResizeSent, CancelsSent, Sent, AutomaticBreakout;
   public DateTime Deadline;
  }
  BreakevenMove beMove;
  sealed class SoloBreakeven
  {
   public int Quantity,Direction;
   public double Average,Price;
   public DateTime Deadline;
   public Order Keep,Sent;
   public Order[] Previous;
   public bool Mutated,Fill,Error,Fallback;
  }
  SoloBreakeven soloBreakeven;
  SoloBreakeven pendingBreakevenPromotion;
  bool soloStopOnly;
  Order cancelledProtection;
  Order stopToTighten;
  readonly HashSet<AccountItem> reported=new HashSet<AccountItem>();
  const string SimCommissionName="OneUp Evaluation - Sim101";
  bool simCommissionChecked;
  int simFillCount=-1;
  DateTime simSessionStart;
  double simSessionNet;
  int qty;double average,bid,ask,last;DateTime lastChange=DateTime.MinValue;
  sealed class ExecutionMark {public DateTime Time;public double Price;public int Side;public bool Entry,Exit;}
  ExecutionMark[] marks=new ExecutionMark[0];
  readonly ExitLifecycleGate exitGate=new ExitLifecycleGate();
  readonly List<Order> companionTakes=new List<Order>();
  readonly HashSet<Order> manualExits=new HashSet<Order>();
  int manualExitDirection;
  Order manualFlatFill;
  readonly HashSet<Order> executedExits=new HashSet<Order>();
  readonly Dictionary<Order,int> executionFills=new Dictionary<Order,int>();
  readonly HashSet<string> seenFills=new HashSet<string>();
  DateTime reconcileAfter=DateTime.MinValue;bool reconcilePending;
  TextBlock cursorText;
  double cursorY=double.NaN;
  [NinjaScriptProperty,Range(1,100000),Display(Name="Общий бюджет убытка, $",GroupName="Риск",Order=0)]public double RiskBudget{get;set;}
  [NinjaScriptProperty,Range(0,1000),Display(Name="Комиссия за вход + выход / контракт, $",GroupName="Риск",Order=1)]public double RoundTripCommission{get;set;}
  [NinjaScriptProperty,Display(Name="Разрешить работу с проп/реальным счётом",GroupName="Разрешение",Order=0)]public bool AllowLiveOrders{get;set;}
  [NinjaScriptProperty,Display(Name="Автостоп после запуска (для новых позиций)",GroupName="Риск",Order=2)]public bool AutoProtectOnLoad{get;set;}
  [NinjaScriptProperty,Display(Name="Автоматический тейк",GroupName="Риск",Order=3)]public bool AutoProfitTarget{get;set;}
  protected override void OnStateChange()
  {
   if(State==State.SetDefaults)
   {
    Name="MNQ Protection Panel";Description="USD futures protection. Auto stop, break-even, breakout and runner.";
    IsOverlay=true;Calculate=Calculate.OnEachTick;IsAutoScale=false;DisplayInDataBox=false;PaintPriceMarkers=false;IsSuspendedWhileInactive=false;
    RiskBudget=300;RoundTripCommission=2;AllowLiveOrders=false;AutoProtectOnLoad=false;AutoProfitTarget=false;
   }
   else if(State==State.Historical&&ChartControl!=null)
    ChartControl.Dispatcher.InvokeAsync((Action)Install);
   else if(State==State.Terminated)
   {
    stopped=true;automatic=false;manualTracking=false;
    lock(apiPanelsLock)apiPanels.RemoveAll(w=>!w.IsAlive||ReferenceEquals(w.Target,this));
    if(selected!=null){selected.PositionUpdate-=PositionChanged;selected.OrderUpdate-=OrderChanged;selected.AccountItemUpdate-=AccountChanged;selected.ExecutionUpdate-=ExecutionChanged;}
    Release();
    if(ChartControl!=null)ChartControl.Dispatcher.InvokeAsync((Action)(()=>{if(timer!=null)timer.Stop();ChartControl.MouseLeftButtonDown-=PickPrice;ChartControl.MouseMove-=PreviewPrice;ChartControl.MouseLeave-=ClearCursorPreview;if(panel!=null)UserControlCollection.Remove(panel);}));
    // Deliberately do NOT cancel protective orders when the indicator is removed.
   }
  }
  Button Button(string text,RoutedEventHandler handler)
  {var b=new Button{Content=text,Margin=new Thickness(1,0.5,1,0.5),Padding=new Thickness(2,0,2,0),FontSize=9.5,MinWidth=0,MinHeight=16,HorizontalContentAlignment=HorizontalAlignment.Center,VerticalContentAlignment=VerticalAlignment.Center,Foreground=Brushes.White,Background=Brushes.DimGray};b.Click+=handler;return b;}
  TextBlock CompactText(Brush color)
  {return new TextBlock{Foreground=color,FontSize=9.5,TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(2,0,2,0)};}
  void UpdateAutoButton(bool enabled)
  {
   autoButton.Content="Авто $"+RiskBudget.ToString("0.##");
   autoButton.Background=enabled?Brushes.DarkRed:Brushes.DimGray;
   autoButton.ToolTip="Автостоп $"+RiskBudget.ToString("0.##")+(enabled?" включён":" выключен");
  }
  void Install()
  {
   if(stopped||panel!=null)return;
   lock(apiPanelsLock){apiPanels.RemoveAll(w=>!w.IsAlive);apiPanels.Add(new WeakReference(this));}
   if(ChartBars!=null)ChartBars.Properties.PlotExecutions=ChartExecutionStyle.DoNotPlot;
   var stack=new StackPanel();
   var header=new DockPanel();
   var currentPrice=Button("↦",(s,e)=>ResetChartView());
   currentPrice.Width=22;currentPrice.ToolTip="К цене · последняя свеча и автошкала";
   AutomationProperties.SetName(currentPrice,"К цене");
   DockPanel.SetDock(currentPrice,Dock.Right);header.Children.Add(currentPrice);
   accountText=CompactText(Brushes.White);header.Children.Add(accountText);stack.Children.Add(header);
   summary=CompactText(Brushes.White);
   stack.Children.Add(summary);
   var row=new UniformGrid{Columns=3};
   autoButton=Button("Авто $300",ToggleAuto);
   beButton=Button("Б/У + ком.",Breakeven);beButton.Background=Brushes.DarkGreen;beButton.ToolTip="Один стоп в Б/У с комиссией на весь остаток. Прежние заявки на выход снимаются после проверки цены.";
   var prices=new UniformGrid{Columns=3};
   var runners=new UniformGrid{Columns=3};
   row.Children.Add(autoButton);
   if(IsNasdaqLayout())
   {
    row.Children.Add(new Border());
    var oco=Button("OCO",ChooseOco);oco.ToolTip="Выбрать на графике стоп и тейк, затем подтвердить парную защиту";
    prices.Children.Add(oco);prices.Children.Add(new Border());
    runners.Children.Add(new Border());runners.Children.Add(new Border());
   }
   else
   {
    manualButton=Button("Ручной",Manual);row.Children.Add(manualButton);
    pickStopButton=Button("Стоп",PickStop);
    pickTargetButton=Button("Тейк",(s,e)=>{pick=2;message="Кликните цену тейка.";});
    var oco=Button("OCO",PlaceProtection);oco.ToolTip="Поставить связанные стоп и тейк";
    prices.Children.Add(oco);prices.Children.Add(pickStopButton);
    runners.Children.Add(new Border());runners.Children.Add(pickTargetButton);
   }
   if(SupportedContract())
   {
    breakoutButton=Button("Пробой",ToggleBreakout);
    prices.Children.Add(breakoutButton);
    runnerButton=Button("⚑ Раннер",ToggleRunner);
    AutomationProperties.SetName(runnerButton,"Пробой Раннер");
    runners.Children.Add(runnerButton);
   }
   row.Children.Add(beButton);stack.Children.Add(row);stack.Children.Add(prices);stack.Children.Add(runners);
   levelsText=CompactText(Brushes.LightSkyBlue);stack.Children.Add(levelsText);
   cursorText=CompactText(Brushes.LightSkyBlue);cursorText.Visibility=Visibility.Collapsed;stack.Children.Add(cursorText);
   stateText=CompactText(Brushes.Gold);stack.Children.Add(stateText);
   panel=new Border{Child=stack,Background=new SolidColorBrush(Color.FromArgb(235,30,32,38)),BorderBrush=Brushes.Gray,BorderThickness=new Thickness(1),Padding=new Thickness(2,1,2,1),CornerRadius=new CornerRadius(3),HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,Width=188,Margin=new Thickness(0,30,0,0)};
   UserControlCollection.Add(panel);ChartControl.MouseLeftButtonDown+=PickPrice;ChartControl.MouseMove+=PreviewPrice;
   ChartControl.MouseLeave+=ClearCursorPreview;
   timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(500)};
   timer.Tick+=(s,e)=>{Tick();KeepChartInView();};
   timer.Start();Tick();
  }
  bool ChartViewReady()
  {
   return !stopped&&ChartControl!=null&&ChartControl.IsVisible&&ChartControl.SlotsPainted>0
    &&ChartBars!=null&&ChartBars.Bars!=null&&ChartBars.Bars.Count>0;
  }
  void ResetChartView()
  {
   if(!ChartViewReady())return;
   var chart=ChartControl;
   var source=PresentationSource.FromVisual(chart);
   if(source==null)return;
   try
   {
    chart.Properties.BarMarginRightUser=RightChartMargin;
    chart.Properties.BarMarginRight=RightChartMargin;
    chart.Properties.ScrollWheelFunction=NinjaTrader.Gui.Chart.ScrollWheelFunction.AdjustHorizontalScale;
    chart.Properties.BarDistance=CompactBarDistance;
    // Invoke this chart's native navigation command, without sending a keyboard event to the terminal.
    chart.OnAutoScaleAndReturnHotKey(chart,new KeyEventArgs(Keyboard.PrimaryDevice,source,Environment.TickCount,Key.End));
    chart.BarWidth=CompactBarWidth;
    chart.InvalidateVisual();
    initialViewPending=false;
   }
   catch(Exception ex){ReportViewError(ex);}
  }
  void KeepChartInView()
  {
   if(!ChartViewReady()||Mouse.LeftButton==MouseButtonState.Pressed||Mouse.RightButton==MouseButtonState.Pressed)return;
   if(initialViewPending){ResetChartView();return;}
   var chart=ChartControl;
   try
   {
    KeepCandlesApart(chart);
    if(!chart.IsScrollArrowVisible)return;
    var bars=ChartBars.Bars;
    var time=bars.GetTime(bars.Count-1);
    var slot=chart.GetSlotIndexByTime(time);
    if(double.IsNaN(slot)||double.IsInfinity(slot)||slot<0||chart.LastSlotPainted-slot<=MaxFutureSlots)return;
    // Ignore unresolved slot maps while a chart is opening or resynchronizing.
    if(Math.Abs((chart.GetTimeBySlotIndex(Math.Round(slot))-time).TotalSeconds)>1)return;
    ResetChartView();
   }
   catch(Exception ex){ReportViewError(ex);}
  }
  void KeepCandlesApart(ChartControl chart)
  {
   if(!chart.Properties.EquidistantBarSpacing || ChartBars.ToIndex <= ChartBars.FromIndex)return;
   int last=Math.Min(ChartBars.ToIndex,ChartBars.Bars.Count-1);
   if(last<1)return;
   double distance=chart.GetXByBarIndex(ChartBars,last)-chart.GetXByBarIndex(ChartBars,last-1);
   if(distance<=0 || chart.GetBarPaintWidth(ChartBars)<distance)return;
   if(distance<MinimumBarDistance)
   {
    chart.Properties.BarDistance=MinimumBarDistance;
    distance=MinimumBarDistance;
   }
   while(chart.BarWidth>1 && chart.GetBarPaintWidth(ChartBars)>=distance)
    chart.BarWidth=Math.Max(1,Math.Ceiling(chart.BarWidth)-1);
   chart.InvalidateVisual();
  }
  void ReportViewError(Exception error)
  {
   if(viewErrorShown)return;
   viewErrorShown=true;
   Print("Compact chart view: "+error.Message);
  }
  DependencyObject Find(DependencyObject root,string id)
  {
   if(root==null)return null;
   if(AutomationProperties.GetAutomationId(root)==id&&root is FrameworkElement visible&&visible.IsVisible)return root;
   for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){var x=Find(VisualTreeHelper.GetChild(root,i),id);if(x!=null)return x;}return null;
  }
  void Bind(Account a)
  {
   if(a==selected)return;
   if(runnerPosition)return;
   soloBreakeven=pendingBreakevenPromotion=null;soloStopOnly=false;ResetManualExits();
   if(selected!=null){selected.PositionUpdate-=PositionChanged;selected.OrderUpdate-=OrderChanged;selected.AccountItemUpdate-=AccountChanged;selected.ExecutionUpdate-=ExecutionChanged;}
   automatic=manualTracking=closing=false;beMove=null;pick=0;stopToTighten=null;Release();selected=a;stop=target=null;group="";knownDirection=managedDirection=0;hasStop=hasTarget=false;reported.Clear();marks=new ExecutionMark[0];
    simCommissionChecked=false;simFillCount=-1;
    breakoutEnabled=breakoutPosition=breakoutChangeFailed=breakoutClosed=ocoPicking=false;
    cancelledProtection=null;
    breakoutAttemptedPrice=null;
    runnerArmed=false;ClearRunnerPosition();
   exitGate.Reset();companionTakes.Clear();executedExits.Clear();executionFills.Clear();seenFills.Clear();reconcilePending=false;startupPending=AutoProtectOnLoad;
   if(selected!=null){selected.PositionUpdate+=PositionChanged;selected.OrderUpdate+=OrderChanged;selected.AccountItemUpdate+=AccountChanged;selected.ExecutionUpdate+=ExecutionChanged;}
   message="Авто выключено. Выбор счёта не меняет существующие заявки.";
  }
  void Tick()
  {
   if(stopped||panel==null)return;
   lock(sync)
   {
   try
   {
    // Chart Trader belongs to the selected tab. Inactive tabs keep their last account binding.
    if(ChartControl!=null&&ChartControl.IsVisible)
    {
     selector=Find(Window.GetWindow(ChartControl),"ChartTraderControlAccountSelector") as AccountSelector;
     if(selector!=null)Bind(selector.SelectedAccount);
    }
    ReadPosition();
    TrackManualExits();
    if(!double.IsNaN(cursorY))RenderCursorPreview();
    if(startupPending&&selected!=null&&Connected()&&SupportedContract()&&(selected.Name.IndexOf("OUP",StringComparison.OrdinalIgnoreCase)>=0||selected.Name=="Sim101")&&(AllowLiveOrders||selected.Name=="Sim101"))
    {
     if(qty==0&&Acquire()){automatic=true;startupPending=false;message="Автостоп вооружён для новых позиций: общий риск $"+RiskBudget+" с комиссией.";}
     else if(qty>0)message="Автостарт ожидает закрытия текущей позиции. Для её защиты нажмите АВТО вручную.";
    }
    if(beMove!=null)AdvanceBreakeven();
    AdvanceSoloBreakeven();
    PromoteProtectiveStopToBreakeven();
    CancelManualExitsAfterFlat();
    if(!reconcilePending&&(automatic||manualTracking||runnerPosition))Reconcile();
    if(reconcilePending&&DateTime.UtcNow>=reconcileAfter){reconcilePending=false;Reconcile();}
     TryBreakoutBreakeven();
     UpdateBreakoutButton();
    if(selected==null){accountText.Text="Выберите счёт";summary.Text="Откройте Chart Trader";summary.ToolTip=summary.Text;UpdateAutoButton(false);levelsText.Text="";stateText.Text="Автостоп выключен";stateText.ToolTip=stateText.Text;return;}
    double cash=selected.Get(AccountItem.CashValue,Currency.UsDollar);
    double grossRealized=selected.Get(AccountItem.GrossRealizedProfitLoss,Currency.UsDollar);
    UpdateExecutionMarks();
    string connection=Connected()?(selected.Connection.PriceStatus==ConnectionStatus.Connected?"подключён":"НЕТ ПОТОКА КОТИРОВОК"):"НЕТ СОЕДИНЕНИЯ";
    bool evaluation=selected.Name.IndexOf("OUP",StringComparison.OrdinalIgnoreCase)>=0;
    bool simulation=selected.Name=="Sim101",summarized=evaluation||simulation;
    if(simulation)EnsureSimCommission();
    double fees=evaluation?SessionFees():0;
    double netDay=simulation?SimDayResult():RiskMath.NetDayResult(grossRealized,fees,fees>0);
    // This Evaluation feed's CashValue/GrossRealizedProfitLoss exclude current-day
    // commissions. Prior settled days are already in CashValue. Never subtract them again.
    // No unrealized PnL or projected exit fee is included: only actually filled sides.
    // Sim101 accounts for the configured native commission itself. Use its CashValue directly.
    string balance=summarized?Money(evaluation?RiskMath.NetSessionCash(cash,fees):cash,AccountItem.CashValue):"";
    string day=double.IsNaN(netDay)||double.IsInfinity(netDay)?"нет данных":netDay.ToString("+$0.00;-$0.00;$0.00");
    accountText.Text=selected.Name+" · "+connection;
    accountText.ToolTip=accountText.Text;
    summary.Text=summarized?"Бал. "+balance+" · День "+day:"Нет расчёта для этого счёта";
    summary.ToolTip=selected.Name+" · "+connection+" · v12.15.1-Compact"+
     (summarized?"\nБаланс с комиссией: "+balance+"\nСегодня чистыми: "+day:"\nБаланс / день с комиссией: OneUp Evaluation или Sim101");
    if(simulation)summary.ToolTip+="\nДень с 17:00 Нью-Йорк · комиссия по ставке OneUp\nШаблон NinjaTrader: "+(selected.Commission==null?"ещё не назначен":selected.Commission.Name);
    UpdateAutoButton(automatic);
    if(pickStopButton!=null)pickStopButton.Content=CanTighten()?"Подт. SL":"Стоп";
    if(qty>0)
    {
     double calculated=RiskMath.Price(average,qty,knownDirection,Instrument.MasterInstrument.PointValue,TickSize,RiskBudget,ContractCommission);
     double calculatedTarget=AutomaticTargetPrice();
     var shownStop=runnerPosition?runnerStop??runnerHandoff?.Stop:stop;
     var shownTarget=runnerPosition?runnerBrackets.Select(x=>x.Target).FirstOrDefault(Live)??runnerHandoff?.Target:target;
     levelsText.Text="SL "+(Live(shownStop)?shownStop.StopPrice.ToString("0.#####"):calculated.ToString("0.#####"))+(Live(shownTarget)?" · TP "+shownTarget.LimitPrice.ToString("0.#####"):!runnerPosition&&(AutoProfitTarget||breakoutPosition)?" · TP "+calculatedTarget.ToString("0.#####"):"");
    }
    else levelsText.Text="Авто при входе · ком. $"+ContractCommission+"/контр.";
    levelsText.ToolTip=levelsText.Text;
    stateText.Text=message;
    stateText.ToolTip=message+"\nSL "+(stop==null?"—":stop.OrderState+" "+stop.StopPrice.ToString("0.#####"))+" · TP "+(target==null?"—":target.OrderState+" "+target.LimitPrice.ToString("0.#####"))+(AllowLiveOrders?"":" · только Sim101");
   }
   catch(Exception ex){message="Ошибка панели: "+ex.Message;if(stateText!=null)stateText.Text=message;}
   }
  }
  string Money(double x,AccountItem item){return double.IsNaN(x)||double.IsInfinity(x)||x==0&&!reported.Contains(item)?"нет данных":x.ToString("$0.00;-$0.00");}
  void EnsureSimCommission()
  {
   if(simCommissionChecked||selected==null||selected.Name!="Sim101"||selected.Commission!=null)return;
   lock(selected.Positions)if(selected.Positions.Any(p=>p.MarketPosition!=MarketPosition.Flat&&p.Quantity>0))return;
   lock(selected.Orders)if(selected.Orders.Any(Live))return;
   simCommissionChecked=true;
   try
   {
    var templates=NinjaTrader.Cbi.Commission.All;
    lock(templates)
    {
     var template=templates.FirstOrDefault(c=>c.Name==SimCommissionName);
     if(template==null)
     {
      template=new NinjaTrader.Cbi.Commission{Name=SimCommissionName};
      template.ByInstrumentType=Enumerable.Range(0,8).Select(i=>new InstrumentCommission{
       Currency=Currency.UsDollar,PerUnit=i==(int)InstrumentType.Future?2.5:0}).ToArray();
      lock(MasterInstrument.All)
       template.ByMasterInstrument=MasterInstrument.All
        .Where(i=>i.InstrumentType==InstrumentType.Future&&RiskMath.EvaluationFee(i.Name,1)==1)
        .GroupBy(i=>i.Name).ToDictionary(g=>g.First(),g=>new InstrumentCommission{Currency=Currency.UsDollar,PerUnit=1});
      template.Save(true);
      if(!templates.Any(c=>c.Name==SimCommissionName))templates.Add(template);
     }
     selected.Commission=template;
    }
   }
   catch(Exception ex){message="Sim101: шаблон комиссии не назначен. "+ex.Message;}
  }
  double SimDayResult()
  {
   var start=NinjaTrader.Core.Globals.ToApplicationTime(RiskMath.SessionStartUtc(DateTime.UtcNow),TimeZoneInfo.Utc);
   Execution[] fills;
   lock(selected.Executions)
   {
    if(simFillCount==selected.Executions.Count&&simSessionStart==start)return simSessionNet;
    fills=selected.Executions.ToArray();
   }
   simSessionNet=SimRealizedAtSession(fills,start);
   simFillCount=fills.Length;simSessionStart=start;
   return simSessionNet;
  }
  static double SimRealizedAtSession(IEnumerable<Execution> fills,DateTime start)
  {
   double net=0;
   var unique=fills.Where(e=>e.Instrument!=null&&e.Quantity>0&&e.MarketPosition!=MarketPosition.Flat)
    .GroupBy(e=>e.ExecutionId+"|"+e.OrderId+"|"+e.Instrument.FullName).Select(g=>g.First());
   foreach(var contract in unique.GroupBy(e=>e.Instrument.FullName))
   {
    int position=0;
    double avg=0;
    foreach(var e in contract.OrderBy(e=>e.Time))
    {
     int side=e.MarketPosition==MarketPosition.Long?1:-1;
     int before=e.Position-side*e.Quantity;
     // Reconcile against the reported post-fill position. An older unobserved opening price is unknown.
     if(before!=position)avg=before==0?0:double.NaN;
     if(e.Time>=start)
     {
      if(before!=0&&Math.Sign(before)!=side)
      {
       if(double.IsNaN(avg))return double.NaN;
       net+=(e.Price-avg)*Math.Sign(before)*Math.Min(Math.Abs(before),e.Quantity)*e.Instrument.MasterInstrument.PointValue;
      }
      net-=RiskMath.EvaluationFee(e.Instrument.MasterInstrument.Name,e.Quantity);
     }
     if(before==0||e.Position!=0&&Math.Sign(e.Position)!=Math.Sign(before))avg=e.Price;
     else if(Math.Sign(before)==side)avg=(avg*Math.Abs(before)+e.Price*e.Quantity)/Math.Abs(e.Position);
     else if(e.Position==0)avg=0;
     position=e.Position;
    }
   }
   return net;
  }
  double SessionFees()
  {
   // Rithmic replays current-session fills on reconnect. Recompute from the snapshot,
   // deduplicated by execution+order, so reconnects and indicator reloads never add twice.
   Execution[] fills;lock(selected.Executions)fills=selected.Executions.ToArray();
   var sessionStart=NinjaTrader.Core.Globals.ToApplicationTime(RiskMath.SessionStartUtc(DateTime.UtcNow),TimeZoneInfo.Utc);
   return fills.Where(x=>x.Instrument!=null&&x.Quantity>0&&x.Time>=sessionStart)
    .GroupBy(x=>x.ExecutionId+"|"+x.OrderId+"|"+x.Instrument.FullName)
    .Sum(g=>RiskMath.EvaluationFee(g.First().Instrument.MasterInstrument.Name,g.First().Quantity));
  }
  void UpdateExecutionMarks()
  {
   if(selected==null||Instrument==null){marks=new ExecutionMark[0];return;}
   Execution[] executions;lock(selected.Executions)executions=selected.Executions.Where(x=>x.Instrument.FullName==Instrument.FullName).ToArray();
   var result=new List<ExecutionMark>();int after=qty*knownDirection;
   // Reconstruct backwards from the actual current position: no assumption that the oldest available execution started flat.
   foreach(var x in executions.Select((e,i)=>new{E=e,I=i}).OrderByDescending(x=>x.E.Time).ThenByDescending(x=>x.I))
   {
    var e=x.E;int side=e.MarketPosition==MarketPosition.Long?1:e.MarketPosition==MarketPosition.Short?-1:0;if(side==0)continue;
    int before=after-side*e.Quantity;bool exits=before!=0&&Math.Sign(before)!=side;
    result.Add(new ExecutionMark{Time=e.Time,Price=e.Price,Side=side,Exit=exits,Entry=!exits||e.Quantity>Math.Abs(before)});after=before;
   }
   marks=result.ToArray();
  }
  bool Connected(){return selected!=null&&selected.Connection!=null&&selected.Connection.Status==ConnectionStatus.Connected;}
  Position ReadPosition()
  {
   qty=0;average=0;knownDirection=0;if(selected==null||Instrument==null)return null;
   Position p;lock(selected.Positions)p=selected.Positions.FirstOrDefault(x=>x.Instrument.FullName==Instrument.FullName&&x.MarketPosition!=MarketPosition.Flat&&x.Quantity>0);
   if(p!=null){qty=p.Quantity;average=p.AveragePrice;knownDirection=p.MarketPosition==MarketPosition.Long?1:-1;}return p;
  }
  bool SupportedContract()
  {
   var master=Instrument?.MasterInstrument;
   return master!=null&&master.InstrumentType==InstrumentType.Future&&master.Currency==Currency.UsDollar&&
    master.PointValue>0&&!double.IsInfinity(master.PointValue)&&master.TickSize>0&&!double.IsInfinity(master.TickSize);
  }
  string RootSymbol{get{return Instrument?.MasterInstrument?.Name;}}
  bool IsNasdaqLayout(){return SupportedContract()&&(RootSymbol=="MNQ"||RootSymbol=="NQ");}
  bool UsesEvaluationFees{get{return selected!=null&&(selected.Name.IndexOf("OUP",StringComparison.OrdinalIgnoreCase)>=0||
    selected.Name=="Sim101"&&(selected.Commission==null||selected.Commission.Name==SimCommissionName));}}
  double ContractCommission{get{return RiskMath.FuturesRoundTripCommission(RootSymbol,RoundTripCommission,UsesEvaluationFees);}}
  double BreakoutTargetPoints{get{return RiskMath.BreakoutDistance(RootSymbol,TickSize);}}
  string BreakoutTargetText{get{return RiskMath.IsIndexProtectionInstrument(RootSymbol)?"10 пунктов":"40 тиков";}}
  double AutomaticTargetPrice()
  {
   double point=Instrument.MasterInstrument.PointValue;
   return breakoutPosition
    ?RiskMath.Target(average,qty,knownDirection,point,TickSize,qty*BreakoutTargetPoints*point,0)
    :RiskMath.Target(average,qty,knownDirection,point,TickSize,RiskBudget,ContractCommission);
  }
  void UpdateBreakoutButton()
  {
   if(breakoutButton==null)return;
   breakoutButton.Background=breakoutEnabled?Brushes.DarkGreen:Brushes.DimGray;
   breakoutButton.ToolTip=(breakoutEnabled?"Пробой включён":"Пробой выключен")+
    " · тейк "+BreakoutTargetText+" от средней цены входа · стоп переносится в Б/У с комиссией при запасе в 2 тика"+
    "\n"+message;
   runnerButton.Background=runnerArmed?Brushes.DarkGreen:Brushes.DimGray;
   runnerButton.ToolTip="Пробой · раннер — тейк "+BreakoutTargetText+" на все контракты, кроме одного. После исполнения тейка стоп остатка переносится в Б/У с комиссией.\n"+message;
  }
  void ToggleBreakout(object sender,RoutedEventArgs e)
  {
   lock(sync)
   {
    if(breakoutEnabled){breakoutEnabled=false;message="Пробой выключен. Действующие заявки сохранены.";UpdateBreakoutButton();return;}
    if(!Writable(false))return;
    if(qty!=0||closing||runnerPosition||Live(stop)||Live(target))
    {message="Включите «Пробой» до входа, когда прежняя защита завершена.";return;}
    if(!Acquire())return;
    automatic=true;startupPending=false;manualTracking=false;
    breakoutPosition=breakoutChangeFailed=breakoutClosed=ocoPicking=false;breakoutAttemptedPrice=null;pick=0;
    breakoutBidAt=breakoutAskAt=DateTime.MinValue;
    runnerArmed=false;breakoutEnabled=true;
    message="Пробой включён: жду входа. Тейк "+BreakoutTargetText+".";
    UpdateBreakoutButton();
   }
  }
  void ToggleRunner(object sender,RoutedEventArgs e)
  {
   lock(sync)
   {
    if(soloBreakeven!=null){message="Б/У: дождитесь подтверждения стопа.";return;}
    if(runnerArmed){runnerArmed=false;message="Новые входы в режиме раннера отключены.";UpdateBreakoutButton();return;}
    if(!Writable(false))return;
    if(closing||runnerPosition||writing||beMove!=null||cancelledProtection!=null||
       reconcilePending&&DateTime.UtcNow<reconcileAfter||qty==0&&(Live(stop)||Live(target)))
    {message="Раннер: дождитесь подтверждения позиции и текущих заявок.";return;}
    RunnerHandoff handoff=null;
    if(qty>0&&!TryPrepareRunnerHandoff(out handoff))return;
    if(!Acquire())return;
    automatic=true;startupPending=false;manualTracking=false;
    breakoutEnabled=false;runnerArmed=true;ocoPicking=false;pick=0;
    breakoutBidAt=breakoutAskAt=DateTime.MinValue;
    if(qty>0)
    {
     ClearBreakoutPosition();
     if(handoff!=null)
     {
      runnerHandoff=handoff;runnerPosition=true;managedDirection=knownDirection;
      stop=target=null;group="";companionTakes.Clear();exitGate.Reset();executedExits.Clear();
     }
     else managedDirection=0;
     message="Раннер: перевожу текущую позицию вместе с её защитой.";
     Reconcile();
    }
    else message="Раннер включён: жду входа. Тейк "+BreakoutTargetText+", один контракт остаётся.";
    UpdateBreakoutButton();
   }
  }
  bool TryPrepareRunnerHandoff(out RunnerHandoff handoff)
  {
   handoff=null;
   var exits=ActiveOrders().Where(x=>SameContract(x)&&ClosingSide(x)).ToArray();
   if(exits.Length==0)return true;
   var oldStop=exits.FirstOrDefault(x=>x.OrderType==OrderType.StopMarket);
   var oldTarget=exits.FirstOrDefault(x=>x.OrderType==OrderType.Limit);
   bool own=oldStop!=null&&oldStop.Name=="MNQPanel.Stop"&&oldStop.OrderEntry==OrderEntry.Automated;
   bool validPair=oldTarget!=null&&own&&oldTarget.Name=="MNQPanel.Target"&&
    oldTarget.OrderEntry==OrderEntry.Automated&&!string.IsNullOrEmpty(oldStop.Oco)&&oldStop.Oco==oldTarget.Oco;
   bool validSingle=exits.Length==1&&(own||oldStop!=null&&IsManualStop(oldStop)&&string.IsNullOrEmpty(oldStop.Oco));
   if(oldStop==null||!(validPair&&exits.Length==2||validSingle)||
      exits.Any(x=>!CanChangeExit(x)||x.Quantity!=qty||x.Filled!=0))
   {message="Раннер: для перевода нужна рабочая защита панели или один отдельный стоп на всю позицию.";return false;}
   handoff=new RunnerHandoff{Stop=oldStop,Target=oldTarget};
   return true;
  }
  double CurrentBreakoutQuote()
  {
   bool buy=knownDirection==1;
   double quote=buy?breakoutBid:breakoutAsk;
   DateTime received=buy?breakoutBidAt:breakoutAskAt;
   return quote>0&&DateTime.UtcNow-received<=TimeSpan.FromMilliseconds(500)?quote:0;
  }
  bool BreakoutQuoteAllows(double price)
  {
   double quote=CurrentBreakoutQuote();
   return quote>0&&knownDirection*(quote-price)>=BreakoutBufferTicks*TickSize-TickSize*.00001;
  }
  void TryBreakoutBreakeven()
  {
   if(!breakoutEnabled||!breakoutPosition||breakoutClosed||breakoutChangeFailed||!automatic||writing||closing||beMove!=null||
      cancelledProtection!=null||soloBreakeven!=null||
      reconcilePending&&DateTime.UtcNow<reconcileAfter||!Ready(stop)||!Ready(target)||
      string.IsNullOrEmpty(stop.Oco)||stop.Oco!=target.Oco||!Writable(true))return;
   if(selected.Connection.PriceStatus!=ConnectionStatus.Connected)return;
   if(knownDirection!=managedDirection||stop.Quantity-stop.Filled!=qty||target.Quantity-target.Filled!=qty)return;
   double price=RiskMath.Breakeven(average,knownDirection,Instrument.MasterInstrument.PointValue,TickSize,ContractCommission);
   if(knownDirection*(price-stop.StopPrice)<=0||
      breakoutAttemptedPrice.HasValue&&Math.Abs(price-breakoutAttemptedPrice.Value)<TickSize*.1)return;
   if(!BreakoutQuoteAllows(price))
   {
    if(message=="Пробой: стоп и тейк отправлены. Жду подтверждения.")message="Пробой: защита подтверждена. Жду Б/У.";
    return;
   }
   beMove=new BreakevenMove{Stop=stop,ExtraStops=new Order[0],Direction=knownDirection,Quantity=qty,
    AutomaticBreakout=true,Deadline=DateTime.UtcNow.AddSeconds(5)};
   AdvanceBreakeven();
  }
  bool Writable(bool requirePosition)
  {
   if(!Connected()){message="Нет соединения. Заявки не отправлены.";return false;}
   if(!SupportedContract()){message="Автостоп, Б/У и раннер доступны для фьючерсов в USD.";return false;}
   if(!AllowLiveOrders&&selected.Name!="Sim101"){message="Сначала проверка на Sim101. Проп/реальный счёт не изменён.";return false;}
   ReadPosition();if(requirePosition&&qty==0){message="Нет открытой позиции по этому контракту. Заявки не отправлены.";return false;}return true;
  }
  bool Acquire()
  {
   string key=selected.Name+"|"+Instrument.FullName;
   lock(owners){if(lease==key)return true;if(owners.Contains(key)){message="Этот счёт и контракт уже обслуживает другая панель.";return false;}owners.Add(key);lease=key;}return true;
  }
  void Release(){lock(owners){if(lease!="")owners.Remove(lease);lease="";}}
  bool Live(Order x){return x!=null&&x.OrderState!=OrderState.Filled&&x.OrderState!=OrderState.Cancelled&&x.OrderState!=OrderState.Rejected;}
  bool Ready(Order x){return x!=null&&(x.OrderState==OrderState.Working||x.OrderState==OrderState.Accepted||x.OrderState==OrderState.PartFilled);}
  bool MarketStopFilling(Order x)
  {return x!=null&&x.OrderType==OrderType.StopMarket&&(x.Filled>0||x.OrderState==OrderState.PartFilled||exitGate.MarketStopIsExecuting(x));}
  bool CanChangeExit(Order x)
  {return exitGate.CanChange(x,Ready(x)&&x.Filled<x.Quantity&&!MarketStopFilling(x));}
  bool RunnerOwn(Order x){return x!=null&&(x==runnerStop||runnerBrackets.Any(b=>b.Stop==x||b.Target==x)||
   runnerHandoff!=null&&(runnerHandoff.Stop==x||runnerHandoff.Target==x));}
  bool Own(Order x){return x!=null&&(ReferenceEquals(x,stop)||ReferenceEquals(x,target)||x==soloBreakeven?.Sent||RunnerOwn(x));}
  bool ClosingSide(Order x){return ClosingSide(x,knownDirection);}
  bool ClosingSide(Order x,int direction)
  {return direction==1?x.OrderAction==OrderAction.Sell:direction==-1&&(x.OrderAction==OrderAction.Buy||x.OrderAction==OrderAction.BuyToCover);}
  bool IsClosingStop(Order x)
  {return ClosingSide(x)&&(x.OrderType==OrderType.StopMarket||x.OrderType==OrderType.StopLimit);}
  bool IsManualStop(Order x)
  {return x.OrderEntry==OrderEntry.Manual&&string.IsNullOrEmpty(x.Name);}
  Order[] ActiveOrders()
  {lock(selected.Orders)return selected.Orders.Where(Live).ToArray();}
  bool SameContract(Order x){return x.Instrument.FullName==Instrument.FullName;}
  bool IsManualExit(Order o)
  {
   return o.OrderEntry==OrderEntry.Manual&&string.IsNullOrEmpty(o.Name)&&
    (o.OrderType==OrderType.StopMarket||o.OrderType==OrderType.StopLimit||o.OrderType==OrderType.Limit);
  }
  void ResetManualExits()
  {
   manualExits.Clear();manualExitDirection=0;manualFlatFill=null;
  }
  void TrackManualExits()
  {
   if(qty==0||manualFlatFill!=null||!Connected()||!AllowLiveOrders&&selected.Name!="Sim101")return;
   if(manualExitDirection!=knownDirection)
   {ResetManualExits();manualExitDirection=knownDirection;}
   foreach(var order in ActiveOrders().Where(o=>SameContract(o)&&ClosingSide(o)&&IsManualExit(o)))
    manualExits.Add(order);
  }
  void CancelManualExitsAfterFlat()
  {
   if(manualFlatFill==null||qty!=0||stopped||writing||!Writable(false)||qty!=0)return;
   var active=ActiveOrders();
   var remaining=active.Where(manualExits.Contains).ToArray();
   if(remaining.Length==0){ResetManualExits();return;}
   if(!Acquire())return;
   var candidates=remaining.Where(o=>exitGate.CanCancel(o,!MarketStopFilling(o)&&(Ready(o)||o.OrderState==OrderState.TriggerPending),
    !string.IsNullOrEmpty(o.Oco)&&(o.Oco==manualFlatFill.Oco||
     manualExits.Any(s=>s!=o&&s.Oco==o.Oco&&ExitFilled(s))||
     active.Any(s=>s.Oco==o.Oco&&!manualExits.Contains(s))))).ToArray();
   var cancel=candidates.Where(o=>string.IsNullOrEmpty(o.Oco)).Concat(candidates.Where(o=>!string.IsNullOrEmpty(o.Oco))
    .GroupBy(o=>o.Oco).Select(g=>g.First())).ToArray();
   if(cancel.Length==0)return;
   try
   {
    if(!Writable(false)||qty!=0)return;
    foreach(var order in candidates)exitGate.SentCancel(order);
    writing=true;
    selected.Cancel(cancel);
    message="Позиция закрыта. Отмена оставшихся ручных стопов и тейков отправлена.";
   }
   catch(Exception ex){message="Проверьте оставшиеся ручные заявки: "+ex.Message;}
   finally{writing=false;}
  }
  bool RestingTake(Order x)
  {
   if(x.OrderType==OrderType.Limit)return Ready(x);
   // A resting MIT is a take; once it has triggered it is an in-flight market exit.
   return x.OrderType==OrderType.MIT&&(x.OrderState==OrderState.Accepted||x.OrderState==OrderState.TriggerPending)&&
          last>0&&knownDirection*(x.StopPrice-last)>0;
  }
  bool ExitInFlight(Order[] orders)
  {return orders.Any(x=>SameContract(x)&&ClosingSide(x)&&!IsClosingStop(x)&&!RestingTake(x));}
  double StopLimitPrice(Order x,double price)
  {return x.OrderType==OrderType.StopLimit?Instrument.MasterInstrument.RoundToTickSize(price+(x.LimitPrice-x.StopPrice)):x.LimitPrice;}
  bool ForeignExits()
  {
   lock(selected.Orders)return selected.Orders.Any(x=>!Own(x)&&x.Instrument.FullName==Instrument.FullName&&Live(x)&&(x.OrderType==OrderType.StopMarket||x.OrderType==OrderType.StopLimit||x.OrderType==OrderType.Limit));
  }
  void ToggleAuto(object sender,RoutedEventArgs e)
  {
   lock(sync)
   {
    startupPending=false;
     if(automatic){automatic=false;breakoutEnabled=runnerArmed=false;message="Авто выключено для новых входов. Текущая защита сохраняется.";return;}
    if(!Writable(false)||!Acquire())return;

    automatic=true;manualTracking=false;message="Автостоп включён: общий риск $"+RiskBudget+" с комиссией.";
    Reconcile();
   }
  }
  void Manual(object sender,RoutedEventArgs e)
  {lock(sync){if(runnerPosition){message="Текущую позицию ведёт раннер.";return;}startupPending=false;automatic=breakoutEnabled=runnerArmed=false;pick=0;message="Ручной режим: укажите две цены и нажмите «Поставить защиту». Существующие заявки не отменены.";}}
  void ChooseOco(object sender,RoutedEventArgs e)
  {
   lock(sync)
   {
    if(soloBreakeven!=null||!Writable(true))return;
    if(breakoutPosition||runnerPosition||Live(stop)||Live(target)||ForeignExits())
    {ocoPicking=false;pick=0;message="Защита уже выставлена или есть другие заявки. OCO не дублируется.";return;}
    if(ocoPicking&&pick==0&&hasStop&&hasTarget&&qty==ocoPickQuantity&&knownDirection==ocoPickDirection)
    {ocoPicking=false;PlaceProtection(sender,e);return;}
    ocoPicking=true;hasStop=hasTarget=false;pick=1;
    ocoPickQuantity=qty;ocoPickDirection=knownDirection;
    message="OCO: кликните цену стопа, затем цену тейка.";
   }
  }
  bool CanTighten(){return automatic&&qty>0&&Ready(stop)&&IsClosingStop(stop);}
  void PickStop(object sender,RoutedEventArgs e)
  {
   lock(sync)
   {
    if(CanTighten()){pick=3;stopToTighten=stop;message="Кликните новую, более близкую цену рабочего стопа.";}
    else{pick=1;message="Кликните цену стопа.";}
   }
  }
  void PickPrice(object sender,MouseButtonEventArgs e)
  {
   if(pick==0||priceScale==null)return;
   var point=e.GetPosition(ChartControl);if(point.Y<ChartPanel.Y||point.Y>ChartPanel.Y+ChartPanel.H)return;
   double price=Instrument.MasterInstrument.RoundToTickSize(priceScale.GetValueByY((float)point.Y));
   if(pick==3)
   {
    pick=0;e.Handled=true;
    lock(sync)
    {
     if(beMove==null&&soloBreakeven==null&&Writable(true)&&CanTighten()&&stop==stopToTighten&&Acquire())
     {
      beMove=new BreakevenMove{Stop=stop,ExtraStops=new Order[0],Direction=knownDirection,Quantity=qty,ManualPrice=price,Deadline=DateTime.UtcNow.AddSeconds(5)};
      AdvanceBreakeven();
     }
     else message="Подтягивание стопа не отправлено: проверьте текущую защиту.";
     stopToTighten=null;
    }
    Tick();return;
   }
    if(pick==1){plannedStop=price;hasStop=true;if(ocoPicking){pick=2;e.Handled=true;message="OCO: кликните цену тейка.";Tick();return;}}
    else{plannedTarget=price;hasTarget=true;}
    pick=0;e.Handled=true;message=ocoPicking?"Цены выбраны. Нажмите OCO для подтверждения.":"Уровень выбран. Заявки ещё не отправлены.";Tick();ChartControl.InvalidateVisual();
  }
  void PreviewPrice(object sender,MouseEventArgs e)
  {
   lock(sync){cursorY=e.GetPosition(ChartControl).Y;RenderCursorPreview();}
  }
  void ClearCursorPreview(object sender,MouseEventArgs e)
  {
   cursorY=double.NaN;
   if(cursorText!=null)cursorText.Visibility=Visibility.Collapsed;
  }
  static double PreviewEntryPrice(OrderType type,double limit,double stop)
  {
   switch(type)
   {
    case OrderType.Limit: return limit;
    case OrderType.StopMarket:
    case OrderType.StopLimit: return stop;
    default: return 0;
   }
  }
  void RenderCursorPreview()
  {
   if(cursorText==null)return;
   if(priceScale==null||ChartPanel==null||double.IsNaN(cursorY)||cursorY<ChartPanel.Y||cursorY>ChartPanel.Y+ChartPanel.H)
   {cursorText.Visibility=Visibility.Collapsed;return;}
   int quantity=qty,direction=knownDirection;
   double entry=average;
   bool limitEntry=false;
   bool pending=quantity==0;
   if(pending)
   {
    if(!Connected()){cursorText.Visibility=Visibility.Collapsed;return;}
    var entries=ActiveOrders().Where(o=>SameContract(o)&&o.OrderEntry==OrderEntry.Manual&&!Own(o)&&
     (o.OrderState==OrderState.Working||o.OrderState==OrderState.Accepted||o.OrderState==OrderState.TriggerPending)&&
     (o.OrderAction==OrderAction.Buy||o.OrderAction==OrderAction.Sell||o.OrderAction==OrderAction.SellShort)&&
     o.Quantity>o.Filled)
     .Select(o=>new{Order=o,Price=PreviewEntryPrice(o.OrderType,o.LimitPrice,o.StopPrice)})
     .Where(o=>o.Price>0&&!double.IsInfinity(o.Price)).Take(2).ToArray();
    if(entries.Length!=1)
    {
     cursorText.Visibility=entries.Length==0?Visibility.Collapsed:Visibility.Visible;
     cursorText.Text="Курсор: несколько заявок на вход.";
     cursorText.ToolTip=cursorText.Text;
     return;
    }
    var order=entries[0].Order;
    quantity=order.Quantity-order.Filled;direction=order.OrderAction==OrderAction.Buy?1:-1;
    limitEntry=order.OrderType==OrderType.Limit;entry=entries[0].Price;
   }
   double price=Instrument.MasterInstrument.RoundToTickSize(priceScale.GetValueByY((float)cursorY));
   double net=RiskMath.NetAtCursor(entry,price,quantity,direction,Instrument.MasterInstrument.PointValue,ContractCommission);
   string amount=net.ToString("+$0.00;-$0.00;$0.00");
   cursorText.Text=pending?(direction==1?"Buy":"Sell")+(limitEntry?" Limit":" Stop")+" ×"+quantity+" · "+amount:
    "Курсор "+price.ToString("0.#####")+" · "+amount;
   cursorText.ToolTip=pending?"Расчёт от цены заявки "+entry.ToString("0.#####")+" до "+price.ToString("0.#####")+
    ", с комиссией. Фактическая цена исполнения может отличаться.":cursorText.Text+" с комиссией по всей позиции (расчёт)";
   cursorText.Visibility=Visibility.Visible;
  }
  void PlaceProtection(object sender,RoutedEventArgs e)
  {
   lock(sync)
   {
    if(runnerPosition){message="Текущую позицию ведёт раннер. Новая пара не создаётся.";return;}
    if(beMove!=null){message="Б/У уже обслуживает рабочую защиту.";return;}
    if(soloBreakeven!=null||!Writable(true)||!Acquire())return;
    if(ForeignExits()){message="Обнаружены другие заявки по этому контракту. Они не изменены; новая пара не отправлена.";return;}
    if(!hasTarget||(!automatic&&!hasStop)){message="Сначала укажите стоп и тейк.";return;}
    double sp=automatic&&!IsNasdaqLayout()?RiskMath.Price(average,qty,knownDirection,Instrument.MasterInstrument.PointValue,TickSize,RiskBudget,ContractCommission):plannedStop;
    if(!ValidStop(sp)||!ValidTarget(plannedTarget))return;
    if(!Live(stop)||!Live(target))group=ExitLifecycleGate.NewOcoGroup();
    if(group==""){message="Нет собственной OCO-группы. Заявки не отправлены.";return;}
    var list=new List<Order>();OrderAction action=knownDirection==1?OrderAction.Sell:OrderAction.BuyToCover;
    if(!Live(stop)){stop=selected.CreateOrder(Instrument,action,OrderType.StopMarket,OrderEntry.Automated,TimeInForce.Gtc,qty,0,sp,group,"MNQPanel.Stop",NinjaTrader.Core.Globals.MaxDate,null);list.Add(stop);}
    if(!Live(target)){target=selected.CreateOrder(Instrument,action,OrderType.Limit,OrderEntry.Automated,TimeInForce.Gtc,qty,plannedTarget,0,group,"MNQPanel.Target",NinjaTrader.Core.Globals.MaxDate,null);list.Add(target);}
    managedDirection=knownDirection;plannedStop=stop!=null?stop.StopPrice:sp;hasStop=true;manualTracking=!automatic;if(list.Count>0)selected.Submit(list);
    message="Защитные заявки отправлены; ожидается подтверждение. OCO обслуживается локальным NinjaTrader.";
   }
  }
  bool ValidStop(double p)
  {
   double market=knownDirection==1?bid:ask;
   if(breakoutPosition||runnerPosition)
   {
    double quote=CurrentBreakoutQuote();
    if(quote>0)market=quote;
   }
   if(market<=0){message="Нет текущего Bid/Ask. Защита не отправлена.";return false;}
   if(knownDirection==1?p>=market:p<=market){message="Стоп уже за текущей ценой. Бюджет нельзя восстановить переносом стопа; автоматическое закрытие не выполняется.";return false;}return true;
  }
  bool ValidTarget(double p)
  {if(knownDirection==1?p<=bid:p>=ask){message="Тейк должен быть на прибыльной стороне от текущей цены. Заявки не отправлены.";return false;}return true;}
  double NetBreakevenPrice()
  {return RiskMath.Breakeven(average,knownDirection,Instrument.MasterInstrument.PointValue,TickSize,ContractCommission);}
  void Breakeven(object sender,RoutedEventArgs e)
  {
   lock(sync)
   {
    if(!Writable(true))return;
    if(selector!=null&&selector.SelectedAccount!=selected)
    {message="Б/У: выбран другой счёт.";return;}
    if(beMove!=null||soloBreakeven!=null)
    {message="Б/У: предыдущий запрос ещё обрабатывается.";return;}
    if(pendingBreakevenPromotion!=null&&SameSoloPosition(pendingBreakevenPromotion)&&Live(pendingBreakevenPromotion.Sent))
    {PromoteProtectiveStopToBreakeven();return;}
    if(!Acquire())return;
    soloBreakeven=new SoloBreakeven{Quantity=qty,Direction=knownDirection,Average=average,Price=NetBreakevenPrice(),
     Deadline=DateTime.UtcNow.AddSeconds(8)};
    AdvanceSoloBreakeven();
   }
  }
  bool ReplaceableExit(Order order)
  {
   if(!IsClosingStop(order)&&order.OrderType!=OrderType.Limit)return false;
   if(order.OrderEntry==OrderEntry.Manual)return string.IsNullOrEmpty(order.Name);
   return Own(order)||order.Name=="MNQPanel.Stop"||order.Name=="MNQPanel.Target"||
    order.Name=="MNQPanel.Runner"||order.Name=="MNQPanel.RunnerMain.Stop"||order.Name=="MNQPanel.RunnerMain.Target";
  }
  bool SameSoloPosition(SoloBreakeven move)
  {return qty==move.Quantity&&knownDirection==move.Direction&&average==move.Average;}
  double SoloQuote()
  {
   if(State!=State.Realtime||selected.Connection.PriceStatus!=ConnectionStatus.Connected)return 0;
   double price=knownDirection==1?GetCurrentBid():GetCurrentAsk();
   return double.IsNaN(price)||double.IsInfinity(price)||price<=0?0:price;
  }
  void FailSoloBreakeven(SoloBreakeven move,string status)
  {
   soloBreakeven=null;
   if(move.Mutated)
   {
    automatic=manualTracking=false;startupPending=AutoProtectOnLoad;
    if(runnerPosition)runnerFault=true;
   }
   message=status;
  }
  void AdvanceSoloBreakeven()
  {
   var move=soloBreakeven;
   if(move==null||writing)return;
   if(!Writable(true)||!SameSoloPosition(move)||move.Fill||move.Error||
      (selector!=null&&selector.SelectedAccount!=selected)||DateTime.UtcNow>=move.Deadline)
   {FailSoloBreakeven(move,"Б/У не подтверждён. Проверьте позицию и рабочие заявки.");return;}
   if(reconcilePending&&DateTime.UtcNow<reconcileAfter)return;
   var active=ActiveOrders();
   var exits=active.Where(o=>SameContract(o)&&ClosingSide(o)).ToArray();
   bool sentOutsideSnapshot=move.Sent!=null&&Live(move.Sent)&&!exits.Contains(move.Sent);
   if(sentOutsideSnapshot)return;
   if(move.Previous==null)
   {
    var tracked=RunnerOrders().Concat(new[]{stop,target}).Concat(companionTakes)
     .Where(o=>o!=null).Distinct().ToArray();
    if(tracked.Any(o=>Live(o)&&!exits.Contains(o))||
       runnerPosition&&RunnerOrders().Any(Live)&&!RiskMath.RunnerPositionConfirmed(qty,runnerExpectedQuantity)||
       exits.Any(o=>o.OrderState==OrderState.CancelPending||o.OrderState==OrderState.CancelSubmitted))
    {message="Б/У: жду подтверждения позиции и прежних заявок.";return;}
    if(exits.Any(o=>!ReplaceableExit(o)||!string.IsNullOrEmpty(o.Oco)&&
       active.Any(s=>s.Oco==o.Oco&&!exits.Contains(s))))
    {FailSoloBreakeven(move,"Б/У: найдена заявка стратегии или OCO с другой заявкой. Защита сохранена.");return;}
    if(exits.Any(o=>!CanChangeExit(o)||o.OrderState==OrderState.PartFilled||o.Filled!=0))
    {message="Б/У: жду подтверждения рабочих заявок.";return;}
    double quote=SoloQuote();
    if(quote==0){message="Б/У: жду котировку.";return;}
    if(exits.Length!=0&&!RiskMath.BreakevenNeedsStop(knownDirection,quote,move.Price))
    {FailSoloBreakeven(move,"Стоп Б/У пока за рынком. Прежние заявки сохранены.");return;}
    move.Previous=exits;
    move.Keep=exits.Where(o=>o.OrderType==OrderType.StopMarket&&
     (string.IsNullOrEmpty(o.Oco)||active.Count(s=>s.Oco==o.Oco)==1))
     .OrderByDescending(o=>knownDirection*o.StopPrice).FirstOrDefault();
    if(move.Keep!=null)move.Price=RiskMath.NeverLoosen(move.Keep.StopPrice,move.Price,knownDirection);
    var remove=exits.Where(o=>o!=move.Keep).ToArray();
    if(remove.Length!=0)
    {
     var cancel=remove.Where(o=>string.IsNullOrEmpty(o.Oco)).Concat(remove.Where(o=>!string.IsNullOrEmpty(o.Oco))
      .GroupBy(o=>o.Oco).Select(g=>g.First())).ToArray();
     try
     {
      if(!Writable(true)||!SameSoloPosition(move)||remove.Any(o=>!CanChangeExit(o)||o.Filled!=0))
      {FailSoloBreakeven(move,"Позиция или заявки изменились. Нажмите Б/У снова.");return;}
      move.Mutated=true;writing=true;
      message="Б/У: жду подтверждения отмены прежних заявок.";
      selected.Cancel(cancel);
     }
     catch(Exception ex){FailSoloBreakeven(move,"Б/У: проверьте результат отмены. "+ex.Message);}
     finally{writing=false;}
     return;
    }
   }
   if(exits.Any(o=>o!=move.Keep&&o!=move.Sent&&!move.Previous.Contains(o))||
      move.Previous.Any(o=>o.Filled!=0||o.OrderState==OrderState.Filled||o.OrderState==OrderState.Rejected))
   {FailSoloBreakeven(move,"Состав заявок изменился. Проверьте позицию и стоп.");return;}
   if(move.Previous.Any(o=>o!=move.Keep&&o.OrderState!=OrderState.Cancelled))return;
   if(exits.Any(o=>o!=move.Keep&&o!=move.Sent))return;
   if(move.Sent!=null)
   {
    if(!Live(move.Sent)){FailSoloBreakeven(move,"Стоп Б/У не принят. Проверьте текущую защиту.");return;}
    if(!Ready(move.Sent)||move.Sent.Quantity!=qty||Math.Abs(move.Sent.StopPrice-move.Price)>=TickSize*.1)return;
    CompleteSoloBreakeven(move);
    return;
   }
   if(move.Keep!=null&&!CanChangeExit(move.Keep))
   {FailSoloBreakeven(move,"Рабочий стоп изменился. Проверьте текущую защиту.");return;}
   double now=SoloQuote();
   if(now==0)return;
   if(!RiskMath.BreakevenNeedsStop(knownDirection,now,move.Price))
   {
    if(move.Keep!=null)
    {FailSoloBreakeven(move,"Цена вернулась за Б/У. Рабочий стоп сохранён.");return;}
    move.Price=RiskMath.Price(average,qty,knownDirection,Instrument.MasterInstrument.PointValue,TickSize,RiskBudget,ContractCommission);
    if(!RiskMath.BreakevenNeedsStop(knownDirection,now,move.Price))
    {
     move.Price=NetBreakevenPrice();
     message="Б/У: защитный стоп по бюджету сейчас за рынком. Жду допустимую цену.";
     return;
    }
    move.Fallback=true;
   }
   try
   {
    if(!Writable(true)||!SameSoloPosition(move)||
       ActiveOrders().Any(o=>SameContract(o)&&ClosingSide(o)&&o!=move.Keep))
    {FailSoloBreakeven(move,"Позиция или заявки изменились. Нажмите Б/У снова.");return;}
    move.Mutated=true;writing=true;move.Deadline=DateTime.UtcNow.AddSeconds(8);
    message="Стоп отправлен. Жду подтверждения брокера.";
    if(move.Keep==null)
    {
     OrderAction action=knownDirection==1?OrderAction.Sell:OrderAction.BuyToCover;
     move.Sent=selected.CreateOrder(Instrument,action,OrderType.StopMarket,OrderEntry.Automated,
      TimeInForce.Gtc,qty,0,move.Price,"","MNQPanel.Stop",NinjaTrader.Core.Globals.MaxDate,null);
     selected.Submit(new[]{move.Sent});
    }
    else
    {
     move.Sent=move.Keep;
     if(move.Sent.Quantity==qty&&Math.Abs(move.Sent.StopPrice-move.Price)<TickSize*.1)
     {CompleteSoloBreakeven(move);return;}
     if(!CanChangeExit(move.Sent))
     {FailSoloBreakeven(move,"Состояние стопа изменилось. Проверьте защиту.");return;}
     move.Sent.StopPriceChanged=move.Price;move.Sent.QuantityChanged=qty;
     selected.Change(new[]{move.Sent});
    }
   }
   catch(Exception ex){FailSoloBreakeven(move,"Б/У: проверьте результат отправки. "+ex.Message);}
   finally{writing=false;}
  }
  void CompleteSoloBreakeven(SoloBreakeven move)
  {
   stop=move.Sent;target=cancelledProtection=null;group=stop.Oco??"";
   closing=false;managedDirection=knownDirection;soloStopOnly=true;
   manualTracking=true;startupPending=false;plannedStop=stop.StopPrice;hasStop=true;hasTarget=false;
   ClearRunnerPosition();ClearBreakoutPosition();companionTakes.Clear();lastChange=DateTime.UtcNow;
   soloBreakeven=null;pendingBreakevenPromotion=move.Fallback?move:null;
   message=move.Fallback?"Защитный стоп подтверждён. Перенесу его в Б/У, когда цена позволит.":"Один стоп Б/У + комиссия подтверждён. Тейка нет.";
  }
  void PromoteProtectiveStopToBreakeven()
  {
   var pending=pendingBreakevenPromotion;
   if(pending==null||soloBreakeven!=null||beMove!=null||writing)return;
   if(!Writable(true)||!SameSoloPosition(pending)||stop!=pending.Sent||!Live(stop)||
      MarketStopFilling(stop)||(selector!=null&&selector.SelectedAccount!=selected))
   {pendingBreakevenPromotion=null;return;}
   if(reconcilePending&&DateTime.UtcNow<reconcileAfter||!CanChangeExit(stop))return;
   if(ActiveOrders().Any(o=>o!=stop&&SameContract(o)&&ClosingSide(o)))
   {
    pendingBreakevenPromotion=null;
    message="Б/У: появилась другая заявка на выход. Рабочий стоп сохранён.";
    return;
   }
   double price=RiskMath.NeverLoosen(stop.StopPrice,NetBreakevenPrice(),knownDirection),quote=SoloQuote();
   if(quote==0||!RiskMath.BreakevenNeedsStop(knownDirection,quote,price))
   {message="Защитный стоп стоит. Жду цену для Б/У.";return;}
   pendingBreakevenPromotion=null;
   soloBreakeven=new SoloBreakeven{Quantity=qty,Direction=knownDirection,Average=average,
    Keep=stop,Previous=new[]{stop},Price=price,Deadline=DateTime.UtcNow.AddSeconds(8)};
   AdvanceSoloBreakeven();
  }
  void EndBreakeven(string status){beMove=null;message=status;}
  void AdvanceBreakeven()
  {
   var move=beMove;
   bool tightening=move.ManualPrice.HasValue;
   if(reconcilePending&&DateTime.UtcNow<reconcileAfter)return;
   if(Live(move.Stop)&&MarketStopFilling(move.Stop))
   {EndBreakeven("Стоп уже исполняется. Ожидаю результат исполнения.");return;}
   if(!Writable(true)||qty!=move.Quantity||knownDirection!=move.Direction)
   {EndBreakeven("Б/У остановлен: проверьте текущую позицию и стоп.");return;}
   if(move.Sent&&Ready(move.Stop)&&move.Stop.Quantity==move.Total&&
      Math.Abs(move.Stop.StopPrice-move.Price)<TickSize*.1&&Math.Abs(move.Stop.LimitPrice-move.Limit)<TickSize*.1)
   {plannedStop=move.Price;hasStop=true;EndBreakeven(tightening?"Новая цена стопа подтверждена.":"Стоп в Б/У с комиссией подтверждён.");return;}
   if(DateTime.UtcNow>=move.Deadline||move.Stop!=null&&!Live(move.Stop)||
      move.ExtraStops.Any(x=>x.OrderState==OrderState.Filled||x.Filled>0||move.CancelsSent&&x.OrderState==OrderState.Rejected))
    {if(move.AutomaticBreakout)breakoutChangeFailed=true;EndBreakeven("Перенос в Б/У не подтверждён. Проверьте рабочий стоп и его количество.");return;}
   if(move.Sent)return;
   var active=ActiveOrders();
   if(ExitInFlight(active)||!tightening&&active.Any(x=>SameContract(x)&&IsClosingStop(x)&&x!=move.Stop&&!move.ExtraStops.Contains(x)))
   {EndBreakeven("Состав заявок изменился. Проверьте заявки перед повторным Б/У.");return;}
   if(move.Stop!=null&&!CanChangeExit(move.Stop)){message="Б/У: жду подтверждения рабочего стопа.";return;}
   double price=move.ManualPrice??RiskMath.Breakeven(average,knownDirection,Instrument.MasterInstrument.PointValue,TickSize,ContractCommission);
   if(tightening)
   {
    if(knownDirection*(price-move.Stop.StopPrice)<=0){EndBreakeven("Укажите цену ближе к рынку. Стоп сохранён.");return;}
   }
   else if(move.Stop!=null)price=RiskMath.NeverLoosen(move.Stop.StopPrice,price,knownDirection);
    if(move.AutomaticBreakout)
    {
     if(!breakoutEnabled||!breakoutPosition||breakoutClosed||!BreakoutQuoteAllows(price)){beMove=null;return;}
    }
    else if(!ValidStop(price)){beMove=null;return;}

   try
   {
    if(move.ExtraStops.Any(Live))
    {
     if(move.CancelsSent){message="Б/У: жду отмены лишних стопов, основной стоп действует.";return;}
     var extras=move.ExtraStops.Where(Live).ToArray();
     // Keep strategy/ATM orders and all other OCO groups outside this operation.
     if(extras.Any(x=>!Ready(x)||x.Filled!=0||!IsManualStop(x)||!string.IsNullOrEmpty(x.Oco)))
     {EndBreakeven("Б/У: лишние стопы нельзя безопасно убрать. Проверьте количество и связки OCO.");return;}
     int remaining=move.Stop.Quantity-move.Stop.Filled;
     if(remaining<qty)
     {EndBreakeven("Б/У: основной стоп покрывает только часть позиции. Проверьте количество.");return;}
     if(remaining>qty)
     {
      if(move.ResizeSent){message="Б/У: жду подтверждения нового размера основного стопа.";return;}
      if(!ValidStop(move.Stop.StopPrice)||!CanChangeExit(move.Stop)){beMove=null;return;}
      move.ResizeSent=true;
      move.Deadline=DateTime.UtcNow.AddSeconds(5);
      move.Stop.QuantityChanged=qty+move.Stop.Filled;
      move.Stop.StopPriceChanged=move.Stop.StopPrice;
      if(move.Stop.OrderType==OrderType.StopLimit)move.Stop.LimitPriceChanged=move.Stop.LimitPrice;
      message="Б/У: уменьшаю основной стоп до остатка позиции по прежней цене.";
      selected.Change(new[]{move.Stop});
      return;
     }
     move.CancelsSent=true;
     move.Deadline=DateTime.UtcNow.AddSeconds(5);
     message="Б/У: отменяю лишние ручные стопы, основной стоп действует.";
     selected.Cancel(extras);
     return;
    }
    if(move.CancelsSent&&move.ExtraStops.Any(x=>x.OrderState!=OrderState.Cancelled))
    {EndBreakeven("Отмена лишних стопов не подтверждена. Проверьте заявки.");return;}

    if(!tightening)
    {
     companionTakes.Clear();
     companionTakes.AddRange(active.Where(x=>!Own(x)&&SameContract(x)&&ClosingSide(x)&&RestingTake(x)));
     managedDirection=knownDirection;
     manualTracking=!automatic;
    }
    move.Price=price;
     if(move.AutomaticBreakout)breakoutAttemptedPrice=price;
    move.Sent=true;
    move.Deadline=DateTime.UtcNow.AddSeconds(5);
    lastChange=DateTime.UtcNow;
    message=tightening?"Перенос стопа отправлен. Жду подтверждения брокера.":"Б/У отправлен. Жду подтверждения брокера.";
    if(move.Stop==null)
    {
     group=ExitLifecycleGate.NewOcoGroup();
     stop=move.Stop=selected.CreateOrder(Instrument,knownDirection==1?OrderAction.Sell:OrderAction.BuyToCover,OrderType.StopMarket,OrderEntry.Automated,TimeInForce.Gtc,qty,0,price,group,"MNQPanel.Stop",NinjaTrader.Core.Globals.MaxDate,null);
     move.Total=qty;
     selected.Submit(new[]{stop});
     return;
    }
    if(stop!=move.Stop){stop=move.Stop;executionFills[stop]=stop.Filled;group=stop.Oco;}
    move.Total=tightening?stop.Quantity:qty+stop.Filled;
    // Keep the native order type and the user's stop-limit offset (and any existing OCO).
    move.Limit=StopLimitPrice(stop,price);
    if(stop.Quantity==move.Total&&Math.Abs(stop.StopPrice-price)<TickSize*.1)
    {plannedStop=price;hasStop=true;EndBreakeven("Рабочий стоп уже в Б/У или защищает лучше.");return;}
    if(!CanChangeExit(stop)){EndBreakeven("Стоп изменил состояние. Ожидаю подтверждение.");return;}
    stop.StopPriceChanged=price;
    stop.QuantityChanged=move.Total;
    if(stop.OrderType==OrderType.StopLimit)stop.LimitPriceChanged=move.Limit;
    selected.Change(new[]{stop});
   }
    catch(Exception ex){if(move.AutomaticBreakout)breakoutChangeFailed=true;EndBreakeven("Ошибка переноса в Б/У: "+ex.Message);}
  }
  void PositionChanged(object sender,PositionEventArgs e)
  {
   lock(sync)
   {
    if(sender!=selected||e.Position.Instrument.FullName!=Instrument.FullName)return;
    int previousQuantity=qty,previousDirection=knownDirection;
    double previousAverage=average;
    ReadPosition();exitGate.Position(qty==0);
    if(qty==0)
    {
     if(ocoPicking){ocoPicking=false;pick=0;}
     if(stop!=null&&stop.OrderState==OrderState.Filled)exitGate.Execution(stop,true);
     if(target!=null&&target.OrderState==OrderState.Filled)exitGate.Execution(target,true);
    }
    // A repeated notification for the snapshot already used to submit the initial bracket is not a new fill.
    if(breakoutPosition&&qty>0&&qty==previousQuantity&&knownDirection==previousDirection&&average==previousAverage)return;
    reconcilePending=true;reconcileAfter=DateTime.UtcNow.AddMilliseconds(300);
   }
  }
  void ExecutionChanged(object sender,ExecutionEventArgs e)
  {
   lock(sync){if(sender!=selected)return;
    simFillCount=-1;
    if(e.Execution.Instrument.FullName!=Instrument.FullName)return;
    int executionSide=e.Execution.MarketPosition==MarketPosition.Long?1:-1;
    bool isClosing=e.Execution.Order!=null&&(Own(e.Execution.Order)||companionTakes.Contains(e.Execution.Order)||managedDirection!=0&&executionSide!=managedDirection);
    var fillOrder=e.Execution.Order;
    bool fresh=fillOrder!=null&&seenFills.Add(e.Execution.ExecutionId+"|"+e.Execution.OrderId);
    if(fresh)
    {
     pendingBreakevenPromotion=null;
     if(soloBreakeven!=null)soloBreakeven.Fill=true;
     if(manualFlatFill!=null&&e.Execution.Position!=0)ResetManualExits();
     if(e.Execution.Position==0&&ClosingSide(fillOrder,manualExitDirection))
     {
      manualFlatFill=fillOrder;
      exitGate.Execution(fillOrder,true);
     }
     int previous;executionFills.TryGetValue(fillOrder,out previous);executionFills[fillOrder]=previous+e.Execution.Quantity;
     if(fillOrder.OrderType==OrderType.StopMarket)exitGate.MarketStopExecution(fillOrder);
     if(runnerPosition)runnerExpectedQuantity=Math.Abs(e.Execution.Position);
     reconcilePending=true;reconcileAfter=DateTime.UtcNow.AddMilliseconds(300);
    }
    bool fullyFilled=fillOrder!=null&&(fillOrder.OrderState==OrderState.Filled||fillOrder.Filled>=fillOrder.Quantity||executionFills.ContainsKey(fillOrder)&&executionFills[fillOrder]>=fillOrder.Quantity);
    if(isClosing&&fullyFilled)executedExits.Add(e.Execution.Order);
    // Execution.Position is the account quantity at this execution, independent of stale OrderState callbacks.
    if(isClosing)
    {
     exitGate.Execution(fillOrder,e.Execution.Position==0,fullyFilled);
     if(fresh&&breakoutPosition&&e.Execution.Position==0)breakoutClosed=true;
    }
    ReadPosition();
    // On the first fill, skip the settling delay only when the execution and the account snapshot agree.
    if(fresh&&!isClosing&&(breakoutEnabled||runnerArmed)&&!breakoutPosition&&!runnerPosition&&managedDirection==0&&qty>0&&
       qty==Math.Abs(e.Execution.Position)&&knownDirection==executionSide&&!Live(stop)&&!Live(target))
    {reconcilePending=false;Reconcile();return;}
    reconcilePending=true;reconcileAfter=DateTime.UtcNow.AddMilliseconds(300);
   }
  }
  void AccountChanged(object sender,AccountItemEventArgs e){lock(sync){if(sender==selected)reported.Add(e.AccountItem);}}
  void OrderChanged(object sender,OrderEventArgs e)
  {
   lock(sync)
   {
    if(sender!=selected)return;
    if(SameContract(e.Order)&&qty>0&&manualFlatFill==null&&ClosingSide(e.Order)&&IsManualExit(e.Order))
    {
     if(manualExitDirection!=knownDirection){ResetManualExits();manualExitDirection=knownDirection;}
     manualExits.Add(e.Order);
    }
    bool fillUpdate=SameContract(e.Order)&&(e.OrderState==OrderState.PartFilled||e.OrderState==OrderState.Filled);
    if(fillUpdate)
    {
     if(e.Order.OrderType==OrderType.StopMarket)exitGate.MarketStopExecution(e.Order);
     reconcilePending=true;reconcileAfter=DateTime.UtcNow.AddMilliseconds(300);
    }
    var replacement=soloBreakeven;
    if(replacement!=null&&(e.Order==replacement.Sent||replacement.Previous!=null&&replacement.Previous.Contains(e.Order)))
    {
     if(fillUpdate)replacement.Fill=true;
     if(e.Error!=ErrorCode.NoError||e.OrderState==OrderState.Rejected)replacement.Error=true;
     return;
    }
    if(RunnerOwn(e.Order))
    {
     if(e.OrderState==OrderState.Rejected){runnerFault=true;runnerArmed=false;message="Заявка раннера отклонена. Проверьте позицию и рабочие стопы.";}
     else if(e.Error!=ErrorCode.NoError&&e.OrderState!=OrderState.Filled)
     {runnerFault=true;runnerArmed=false;message="Изменение заявки раннера отклонено. Проверьте защиту.";}
     return;
    }
    if(beMove!=null&&(e.Order==beMove.Stop||beMove.ExtraStops.Contains(e.Order))&&e.Error!=ErrorCode.NoError)
    {if(beMove.AutomaticBreakout)breakoutChangeFailed=true;EndBreakeven("Брокер отклонил изменение Б/У. Проверьте рабочие заявки.");}
    if(!Own(e.Order)&&!companionTakes.Contains(e.Order))return;
    if(e.Order.OrderState==OrderState.Rejected){automatic=false;breakoutEnabled=false;manualTracking=false;beMove=null;startupPending=AutoProtectOnLoad;message="ЗАЩИТНАЯ ЗАЯВКА ОТКЛОНЕНА. Проверьте позицию и заявки: "+e.Order.Name;return;}
    ReadPosition();bool siblingFilled=stop!=null&&stop.OrderState==OrderState.Filled||target!=null&&target.OrderState==OrderState.Filled||!string.IsNullOrEmpty(e.Order.Oco)&&executedExits.Any(x=>x.Oco==e.Order.Oco);
    if(e.Order.OrderState==OrderState.Cancelled&&qty>0&&!siblingFilled&&!closing)
    {
     // The Close button can cancel protection before the account reports the fill.
     cancelledProtection=e.Order;
     reconcilePending=true;reconcileAfter=DateTime.UtcNow.AddSeconds(1);
     message="Проверяю позицию после отмены защиты.";
     return;
    }
    if(closing&&!Live(stop)&&!Live(target)&&!companionTakes.Any(Live))
     {stop=target=null;group="";closing=false;managedDirection=0;companionTakes.Clear();ClearBreakoutPosition();}
    if(!fillUpdate&&Ready(e.Order)&&!writing){TryBreakoutBreakeven();Reconcile();}
   }
  }
  void ClearBreakoutPosition()
  {
   breakoutPosition=breakoutChangeFailed=breakoutClosed=false;
   breakoutAttemptedPrice=null;
  }
  void ClearRunnerPosition()
  {
   runnerPosition=runnerFault=runnerMoveSent=false;
   runnerStop=null;runnerBrackets.Clear();runnerExpectedQuantity=null;runnerHandoff=null;
  }
  bool ExitFilled(Order order)
  {return order!=null&&(order.OrderState==OrderState.Filled||executedExits.Contains(order));}
  bool RunnerGroupFilled(RunnerBracket b)
  {return ExitFilled(b.Stop)||ExitFilled(b.Target);}
  IEnumerable<Order> RunnerOrders()
  {return runnerBrackets.SelectMany(b=>new[]{b.Stop,b.Target}).Concat(new[]{runnerStop,runnerHandoff?.Stop,runnerHandoff?.Target}).Where(x=>x!=null);}
  Order CreateRunnerExit(OrderType type,double price,string oco,string name)
  {
   return selected.CreateOrder(Instrument,knownDirection==1?OrderAction.Sell:OrderAction.BuyToCover,
    type,OrderEntry.Automated,TimeInForce.Gtc,1,type==OrderType.Limit?price:0,type==OrderType.StopMarket?price:0,
    oco,name,NinjaTrader.Core.Globals.MaxDate,null);
  }
  void SubmitRunnerProtection(bool addRunner,int main,double sp,double tp)
  {
   var create=new List<Order>();
   if(addRunner)
   {
    runnerStop=CreateRunnerExit(OrderType.StopMarket,sp,"","MNQPanel.Runner");
    create.Add(runnerStop);
   }
   for(int i=0;i<main;i++)
   {
    // One contract per pair avoids a partially filled multi-contract target leaving an oversized stop.
    string oco=ExitLifecycleGate.NewOcoGroup();
    var bracket=new RunnerBracket{Stop=CreateRunnerExit(OrderType.StopMarket,sp,oco,"MNQPanel.RunnerMain.Stop"),
     Target=CreateRunnerExit(OrderType.Limit,tp,oco,"MNQPanel.RunnerMain.Target")};
    runnerBrackets.Add(bracket);create.Add(bracket.Stop);create.Add(bracket.Target);
   }
   lastChange=DateTime.UtcNow;
   selected.Submit(create);
  }
  void AdvanceRunnerHandoff()
  {
   var h=runnerHandoff;
   bool paired=h.Target!=null;
   if(!Live(h.Stop)||paired&&!Live(h.Target))
   {
    if(Live(h.Stop)||Live(h.Target))return; // Native OCO still resolving.
    if(ExitFilled(h.Stop)||ExitFilled(h.Target)){runnerHandoff=null;return;}
    runnerFault=true;runnerArmed=false;message="Прежняя защита снята при переводе. Проверьте позицию.";return;
   }
   if(h.Stop.Filled!=0||paired&&h.Target.Filled!=0)
   {
    message="Раннер: прежняя защита исполняется. Перевод ожидает завершения.";
    return;
   }
   if(h.StepQuantity>0&&DateTime.UtcNow>=h.Deadline&&
      (h.Stop.Quantity!=h.StepQuantity||paired&&h.Target.Quantity!=h.StepQuantity))
   {runnerFault=true;runnerArmed=false;message="Раннер: изменение старой защиты не подтверждено. Проверьте заявки.";return;}
   if(!CanChangeExit(h.Stop)||paired&&!CanChangeExit(h.Target))return;
   if(h.StepQuantity>0&&h.Stop.Quantity==h.StepQuantity&&(!paired||h.Target.Quantity==h.StepQuantity))
   {h.StepQuantity=0;h.TargetSent=h.StopSent=false;}
   var active=runnerBrackets.Where(b=>!RunnerGroupFilled(b)&&!b.Reducing).ToArray();
   if(active.Any(b=>!CanChangeExit(b.Stop)||!CanChangeExit(b.Target))||
      runnerStop!=null&&!CanChangeExit(runnerStop)||
      runnerBrackets.Any(b=>RunnerGroupFilled(b)&&(Live(b.Stop)||Live(b.Target))))return;
   int allocated=active.Length+(runnerStop!=null?1:0);
   int spare=RiskMath.RunnerHandoffSpare(qty,h.Stop.Quantity,allocated);
   if(spare<0)
   {runnerFault=true;runnerArmed=false;message="Остаток позиции изменился во время перевода. Проверьте рабочие заявки.";return;}
   double point=Instrument.MasterInstrument.PointValue;
   double tp=RiskMath.Target(average,1,knownDirection,point,TickSize,BreakoutTargetPoints*point,0);
   if(spare>0&&h.StepQuantity==0)
   {
    bool addRunner=paired&&runnerStop==null;
    double sp=RiskMath.NeverLoosen(h.Stop.StopPrice,
      RiskMath.Price(average,qty,knownDirection,point,TickSize,RiskBudget,ContractCommission),knownDirection);
    if(!ValidStop(sp))return;
    SubmitRunnerProtection(addRunner,spare-(addRunner?1:0),sp,tp);
    return;
   }
   if(h.StepQuantity==0)
   {
    if(h.Stop.Quantity==1&&(!paired||h.Target.Quantity==1))
    {
     if(paired&&runnerStop==null)
     {message="Раннер: оставляю действующую пару на один контракт до добора.";return;}
     if(paired)runnerBrackets.Add(new RunnerBracket{Stop=h.Stop,Target=h.Target});
     else runnerStop=h.Stop;
     runnerHandoff=null;
     message="Позиция переведена в «Пробой · раннер».";
     return;
    }
    h.StepQuantity=h.Stop.Quantity-1;h.Deadline=DateTime.UtcNow.AddSeconds(8);
   }
   if(paired&&h.Target.Quantity!=h.StepQuantity)
   {
    if(h.TargetSent)return;
    h.Target.QuantityChanged=h.StepQuantity;h.Target.LimitPriceChanged=h.Target.LimitPrice;
    h.TargetSent=true;lastChange=DateTime.UtcNow;selected.Change(new[]{h.Target});return;
   }
   if(h.StopSent||!ValidStop(h.Stop.StopPrice))return;
   h.Stop.QuantityChanged=h.StepQuantity;h.Stop.StopPriceChanged=h.Stop.StopPrice;
   h.StopSent=true;lastChange=DateTime.UtcNow;selected.Change(new[]{h.Stop});
  }
  void ReconcileRunner()
  {
   if(qty==0)
   {
    exitGate.Position(true);
    var all=RunnerOrders().ToArray();
    var pending=all.Where(x=>exitGate.CanCancel(x,Ready(x)&&!MarketStopFilling(x),
       !string.IsNullOrEmpty(x.Oco)&&all.Any(y=>y!=x&&y.Oco==x.Oco&&ExitFilled(y)))).ToArray();
    if(pending.Length>0)
    {
     // Cancel one working leg per OCO. Its sibling is cancelled by the connection.
     var cancel=pending.GroupBy(x=>string.IsNullOrEmpty(x.Oco)?x.OrderId:x.Oco).Select(g=>g.First()).ToArray();
     foreach(var order in pending)exitGate.SentCancel(order);
     selected.Cancel(cancel);
    }
    if(all.Any(Live))return;
    ClearRunnerPosition();managedDirection=0;exitGate.Reset();executedExits.Clear();
    message=runnerArmed?"Раннер включён: жду входа.":"Позиция закрыта. Защита раннера завершена.";return;
   }
   if(!RiskMath.RunnerPositionConfirmed(qty,runnerExpectedQuantity)||
      RunnerOrders().Any(x=>x.OrderState==OrderState.Filled&&!executedExits.Contains(x)))
   {message="Раннер: жду подтверждения остатка позиции.";return;}
   if(!runnerPosition)
   {
    if(ActiveOrders().Any(x=>SameContract(x)&&ClosingSide(x)&&!Own(x)))
    {message="Раннер: найдены другие заявки на выход. Проверьте защиту.";return;}
    exitGate.Reset();executedExits.Clear();managedDirection=knownDirection;runnerPosition=true;
   }
   if(runnerFault)return;
   if((DateTime.UtcNow-lastChange).TotalMilliseconds<750)return;
   if(knownDirection!=managedDirection)
   {runnerFault=true;runnerArmed=false;message="Направление сменилось. Проверьте все заявки раннера.";return;}
   if(runnerHandoff!=null)
   {
    if(ActiveOrders().Any(x=>SameContract(x)&&ClosingSide(x)&&!Own(x)))return;
    try{writing=true;AdvanceRunnerHandoff();}
    catch(Exception ex){runnerFault=true;runnerArmed=false;message="Ошибка перевода в раннер: "+ex.Message;}
    finally{writing=false;}
    return;
   }
   if(runnerStop!=null&&!Live(runnerStop))
   {
    // If the runner itself filled ahead of other stops, let their execution and OCO settle.
    if(ExitFilled(runnerStop)){message="Стоп раннера исполнен. Ожидаю остальные исполнения.";return;}
    runnerFault=true;runnerArmed=false;message="Стоп раннера снят. Проверьте оставшуюся позицию.";return;
   }
   if(runnerStop!=null&&!CanChangeExit(runnerStop))return;
   if(runnerBrackets.Any(b=>RunnerGroupFilled(b)&&
      (ExitFilled(b.Stop)&&Live(b.Target)||ExitFilled(b.Target)&&Live(b.Stop))))return;
   var open=runnerBrackets.Where(b=>!RunnerGroupFilled(b)&&!b.Reducing).ToArray();
   if(open.Any(b=>!Live(b.Target)||!Live(b.Stop)))
   {runnerFault=true;runnerArmed=false;message="OCO раннера снята. Проверьте защиту.";return;}
   if(runnerBrackets.Any(b=>b.Reducing&&(Live(b.Target)||Live(b.Stop)))||
      open.Any(b=>!CanChangeExit(b.Stop)||!CanChangeExit(b.Target)))return;
   if(ActiveOrders().Any(x=>SameContract(x)&&ClosingSide(x)&&!Own(x)))
   {message="Раннер: другая заявка на выход ещё активна.";return;}
   try
   {
    writing=true;
    int required=qty-1;
    if(open.Length>required)
    {
     var surplus=open.Skip(required).ToArray();
     foreach(var b in surplus)b.Reducing=true;
     lastChange=DateTime.UtcNow;selected.Cancel(surplus.Select(b=>b.Target).ToArray());
     return;
    }
    double point=Instrument.MasterInstrument.PointValue;
    double initial=RiskMath.Price(average,qty,knownDirection,point,TickSize,RiskBudget,ContractCommission);
    double profit=RiskMath.Target(average,1,knownDirection,point,TickSize,BreakoutTargetPoints*point,0);
    int missing=RiskMath.BreakoutMainQuantity(qty,open.Length);
    if(runnerStop==null||missing>0)
    {
     if(!ValidStop(initial)){message="Раннер: цена автостопа недоступна. Проверьте защиту.";return;}
     message="Раннер: стоп на остаток и тейк "+BreakoutTargetText+" на "+required+" контр.";
     SubmitRunnerProtection(runnerStop==null,missing,initial,profit);return;
    }
    bool tookProfit=runnerBrackets.Any(b=>ExitFilled(b.Target));
    double quote=CurrentBreakoutQuote();
    bool singleReachedTarget=runnerBrackets.Count==0&&quote>0&&knownDirection*(quote-profit)>=0;
    double bePrice=NetBreakevenPrice();
    bool moveToBe=(RiskMath.BreakoutRunnerMayMove(qty,tookProfit||singleReachedTarget,open.Length>0))
      &&BreakoutQuoteAllows(bePrice);
    if(runnerMoveSent&&knownDirection*(runnerStop.StopPrice-bePrice)>=-TickSize*.1)
     message="Раннер: стоп в Б/У с комиссией подтверждён.";
    double runnerPrice=RiskMath.NeverLoosen(runnerStop.StopPrice,moveToBe?bePrice:initial,knownDirection);
    var change=new List<Order>();
    if(Math.Abs(runnerStop.StopPrice-runnerPrice)>TickSize*.1&&ValidStop(runnerPrice))
    {runnerStop.StopPriceChanged=runnerPrice;change.Add(runnerStop);if(moveToBe)runnerMoveSent=true;}
    foreach(var b in open)
    {
     double p=RiskMath.NeverLoosen(b.Stop.StopPrice,initial,knownDirection);
     if(Math.Abs(b.Stop.StopPrice-p)>TickSize*.1&&ValidStop(p))
     {b.Stop.StopPriceChanged=p;change.Add(b.Stop);}
     if(Math.Abs(b.Target.LimitPrice-profit)>TickSize*.1)
     {b.Target.LimitPriceChanged=profit;change.Add(b.Target);}
    }
    if(change.Count>0&&change.All(CanChangeExit))
    {
     if(moveToBe)message="Раннер: Б/У отправлен, жду подтверждения.";
     lastChange=DateTime.UtcNow;selected.Change(change);
    }
    else if(qty==1&&tookProfit&&!moveToBe&&!runnerMoveSent)
     message="Тейк исполнен. Раннер под стопом, жду цену для Б/У.";
   }
   catch(Exception ex){runnerFault=true;runnerArmed=false;message="Ошибка защиты раннера: "+ex.Message;}
   finally{writing=false;}
  }
  void Reconcile()
  {
   if(stopped||writing||beMove!=null||soloBreakeven!=null||!Writable(false))return;
   if(reconcilePending&&DateTime.UtcNow<reconcileAfter)return;
   if(runnerPosition||(runnerArmed&&automatic&&qty>0&&managedDirection==0&&!closing))
   {ReconcileRunner();return;}
   if(cancelledProtection!=null)
   {
    var cancelled=cancelledProtection;
    cancelledProtection=null;
    bool pairedFill=!string.IsNullOrEmpty(cancelled.Oco)&&executedExits.Any(x=>x.Oco==cancelled.Oco);
    if(qty>0&&!pairedFill&&!breakoutClosed)
    {
     automatic=breakoutEnabled=manualTracking=false;startupPending=AutoProtectOnLoad;
     message="Защитная заявка отменена. Проверьте текущую позицию.";
     return;
    }
   }
   if(qty>0&&(DateTime.UtcNow-lastChange).TotalMilliseconds<750)return;
   if(closing){message="Ожидание отмены предыдущей защиты. Новая пара пока не создаётся.";return;}
     if(qty>0&&breakoutClosed)
    {
      if(Live(stop)||Live(target)){message="Проверьте рабочие заявки: жду завершения прежней OCO-пары.";return;}
     stop=target=null;group="";managedDirection=0;hasStop=hasTarget=false;
     ClearBreakoutPosition();
    }
   if(qty>0&&managedDirection==0){exitGate.Reset();executedExits.Clear();}
   if(qty>0&&managedDirection!=0&&knownDirection!=managedDirection)
    {automatic=manualTracking=breakoutEnabled=false;closing=true;var old=new[]{stop,target}.Where(Live).ToArray();if(old.Length>0)selected.Cancel(old);message="Направление позиции сменилось: прежняя защита отменяется, авто отключено. Нужна повторная активация.";return;}
   if(qty==0)
   {
     if(ocoPicking){ocoPicking=false;pick=0;}
    var candidates=new[]{stop,target}.Concat(companionTakes).Where(x=>x!=null).Distinct().ToArray();
    var filledLegs=candidates.Where(f=>f.OrderState==OrderState.Filled).Concat(executedExits).Distinct().ToArray();
    var orders=candidates.Where(x=>exitGate.CanCancel(x,Ready(x)&&!MarketStopFilling(x),!string.IsNullOrEmpty(x.Oco)&&filledLegs.Any(f=>!ReferenceEquals(f,x)&&f.Oco==x.Oco))).ToArray();
    foreach(var x in orders)exitGate.SentCancel(x);
      closing=orders.Length>0||(breakoutPosition)&&candidates.Any(Live);
     if(orders.Length>0)selected.Cancel(orders);
    if(!candidates.Any(Live)){stop=target=null;group="";managedDirection=0;companionTakes.Clear();hasStop=hasTarget=soloStopOnly=false;lastChange=DateTime.MinValue;ClearBreakoutPosition();}
    manualTracking=false;message=candidates.Any(Live)?"Позиция закрыта. Ожидается завершение исполнений/OCO; повторные отмены не отправляются.":
     runnerArmed?"Раннер включён: жду входа. Тейк "+BreakoutTargetText+", один контракт остаётся.":
     breakoutEnabled?"Пробой включён: жду входа. Тейк "+BreakoutTargetText+".":"Позиция закрыта. Защитных заявок нет.";return;
   }
   // After a confirmed scale-out the filled leg may be smaller than the remaining account position.
   // Never reuse it or its OCO id. The 300 ms execution/position settling fence above runs first.
   if(stop!=null&&stop.OrderState==OrderState.Filled)stop=null;
   if(target!=null&&target.OrderState==OrderState.Filled)target=null;
   if(Live(stop)&&MarketStopFilling(stop))
   {message="Стоп уже исполняется. Ожидаю результат исполнения.";return;}
   if(!automatic&&!manualTracking)return;
    if(automatic&&breakoutEnabled&&managedDirection==0)breakoutPosition=true;
   try
   {
    writing=true;
    if(automatic)
    {
     Order[] other;lock(selected.Orders)other=selected.Orders.Where(x=>!Own(x)&&x.Instrument.FullName==Instrument.FullName&&Live(x)&&ClosingSide(x)).ToArray();
      if(breakoutPosition&&other.Length>0){message="Пробой: есть другие заявки на выход. Автоматическая пара не дублируется.";return;}
     var others=other.Where(x=>x.OrderType==OrderType.StopMarket||x.OrderType==OrderType.StopLimit).ToArray();
     if(others.Length>0)
     {
      if(!Live(stop)&&others.Length==1&&others[0].OrderType==OrderType.StopMarket&&Ready(others[0]))
      {stop=others[0];executionFills[stop]=stop.Filled;managedDirection=knownDirection;}
      else{message="Проверьте другие стопы по этому контракту: новая защита не дублируется.";return;}
     }
     companionTakes.Clear();companionTakes.AddRange(other.Where(x=>x.OrderType==OrderType.Limit||RestingTake(x)));
    }
     bool autoTarget=!soloStopOnly&&(AutoProfitTarget||breakoutPosition);
     bool missingLeg=!Live(stop)||(autoTarget&&!Live(target));
     if(automatic&&missingLeg&&(!breakoutPosition||!Live(stop)&&!Live(target)))
    {

     double p=RiskMath.Price(average,qty,knownDirection,Instrument.MasterInstrument.PointValue,TickSize,RiskBudget,ContractCommission);
      double t=AutomaticTargetPrice();
      if(!ValidStop(p)||(autoTarget&&!breakoutPosition&&!ValidTarget(t)))return;
     group=ExitLifecycleGate.NewOcoGroup();
     var create=new List<Order>();OrderAction action=knownDirection==1?OrderAction.Sell:OrderAction.BuyToCover;
     if(!Live(stop)){stop=selected.CreateOrder(Instrument,action,OrderType.StopMarket,OrderEntry.Automated,TimeInForce.Gtc,qty,0,p,group,"MNQPanel.Stop",NinjaTrader.Core.Globals.MaxDate,null);create.Add(stop);}
      if(autoTarget&&!Live(target)){target=selected.CreateOrder(Instrument,action,OrderType.Limit,OrderEntry.Automated,TimeInForce.Gtc,qty,t,0,group,"MNQPanel.Target",NinjaTrader.Core.Globals.MaxDate,null);create.Add(target);}
      managedDirection=knownDirection;plannedStop=p;plannedTarget=t;hasStop=true;hasTarget=autoTarget;lastChange=DateTime.UtcNow;
      message=breakoutPosition?"Пробой: стоп и тейк отправлены. Жду подтверждения.":"Автостоп отправлен; ожидается подтверждение брокера.";
      selected.Submit(create);return;
    }
    var change=new List<Order>();
    if(CanChangeExit(stop))
    {
     double p=automatic?RiskMath.NeverLoosen(stop.StopPrice,RiskMath.Price(average,qty,knownDirection,Instrument.MasterInstrument.PointValue,TickSize,RiskBudget,ContractCommission),knownDirection):stop.StopPrice;
     int total=qty+stop.Filled;
     if((Math.Abs(stop.StopPrice-p)>TickSize*.1||stop.Quantity!=total)&&ValidStop(p))
     {if(stop.OrderType==OrderType.StopLimit)stop.LimitPriceChanged=StopLimitPrice(stop,p);stop.StopPriceChanged=p;stop.QuantityChanged=total;change.Add(stop);plannedStop=p;}
    }
     if(CanChangeExit(target))
    {
      double t=automatic&&autoTarget?AutomaticTargetPrice():target.LimitPrice;
      if(target.Quantity!=qty+target.Filled||Math.Abs(target.LimitPrice-t)>TickSize*.1)
      {
       target.QuantityChanged=qty+target.Filled;target.LimitPriceChanged=t;change.Add(target);
       plannedTarget=t;
      }
    }
      if(change.Count>0&&change.All(CanChangeExit)){lastChange=DateTime.UtcNow;message="Пересчёт защиты по текущему размеру позиции; ожидается подтверждение.";selected.Change(change);}
     else if(breakoutPosition&&missingLeg)message="Пробой: проверьте стоп и тейк. Связка не восстановлена.";
   }
    catch(Exception ex){automatic=false;breakoutEnabled=false;message="Ошибка защиты: "+ex.Message;}
   finally{writing=false;}
  }
  protected override void OnBarUpdate()
  {
   if(State!=State.Realtime)return;
   bid=GetCurrentBid();ask=GetCurrentAsk();last=Close[0];apiQuoteTime=DateTime.UtcNow;
  }
  protected override void OnMarketData(MarketDataEventArgs e)
  {
   if(State!=State.Realtime||!(breakoutEnabled||runnerArmed||runnerPosition)||e.Instrument.FullName!=Instrument.FullName)return;
   lock(sync)
   {
    if(stopped)return;
    if(e.MarketDataType==MarketDataType.Bid){breakoutBid=e.Price;breakoutBidAt=DateTime.UtcNow;}
    else if(e.MarketDataType==MarketDataType.Ask){breakoutAsk=e.Price;breakoutAskAt=DateTime.UtcNow;}
    else return;
    TryBreakoutBreakeven();
    if(runnerPosition&&qty==1)Reconcile();
   }
  }
  protected override void OnRender(ChartControl chart,ChartScale scale)
  {
   priceScale=scale;
   if(RenderTarget==null||ChartBars==null)return;
   try
   {
    foreach(var m in marks)
    {
     int bar=Bars.GetBar(m.Time);if(bar<ChartBars.FromIndex||bar>ChartBars.ToIndex)continue;
     float x=chart.GetXByBarIndex(ChartBars,bar),y=scale.GetYByValue(m.Price);
     using(var ink=new SharpDX.Direct2D1.SolidColorBrush(RenderTarget,m.Side==1?new SharpDX.Color4(.1f,.4f,1,1):new SharpDX.Color4(.9f,.1f,.7f,1)))
     {
      if(m.Exit)RenderTarget.DrawLine(new SharpDX.Vector2(x-5,y),new SharpDX.Vector2(x+5,y),ink,2);
      if(m.Entry)
      {
       float tip=y+(m.Side==1?5:-5),baseY=tip+(m.Side==1?6:-6);
       using(var geometry=new SharpDX.Direct2D1.PathGeometry(NinjaTrader.Core.Globals.D2DFactory))
       {using(var sink=geometry.Open()){sink.BeginFigure(new SharpDX.Vector2(x,tip),SharpDX.Direct2D1.FigureBegin.Filled);sink.AddLine(new SharpDX.Vector2(x-4,baseY));sink.AddLine(new SharpDX.Vector2(x+4,baseY));sink.EndFigure(SharpDX.Direct2D1.FigureEnd.Closed);sink.Close();}RenderTarget.FillGeometry(geometry,ink);}
      }
     }
    }
   }catch{}
  }
 }
}

#region NinjaScript generated code. Neither change nor remove.

namespace NinjaTrader.NinjaScript.Indicators
{
	public partial class Indicator : NinjaTrader.Gui.NinjaScript.IndicatorRenderBase
	{
		private MNQProtectionPanel[] cacheMNQProtectionPanel;
		public MNQProtectionPanel MNQProtectionPanel()
		{
			return MNQProtectionPanel(Input);
		}

		public MNQProtectionPanel MNQProtectionPanel(ISeries<double> input)
		{
			if (cacheMNQProtectionPanel != null)
				for (int idx = 0; idx < cacheMNQProtectionPanel.Length; idx++)
					if (cacheMNQProtectionPanel[idx] != null &&  cacheMNQProtectionPanel[idx].EqualsInput(input))
						return cacheMNQProtectionPanel[idx];
			return CacheIndicator<MNQProtectionPanel>(new MNQProtectionPanel(), input, ref cacheMNQProtectionPanel);
		}
	}
}

namespace NinjaTrader.NinjaScript.MarketAnalyzerColumns
{
	public partial class MarketAnalyzerColumn : MarketAnalyzerColumnBase
	{
		public Indicators.MNQProtectionPanel MNQProtectionPanel()
		{
			return indicator.MNQProtectionPanel(Input);
		}

		public Indicators.MNQProtectionPanel MNQProtectionPanel(ISeries<double> input )
		{
			return indicator.MNQProtectionPanel(input);
		}
	}
}

namespace NinjaTrader.NinjaScript.Strategies
{
	public partial class Strategy : NinjaTrader.Gui.NinjaScript.StrategyRenderBase
	{
		public Indicators.MNQProtectionPanel MNQProtectionPanel()
		{
			return indicator.MNQProtectionPanel(Input);
		}

		public Indicators.MNQProtectionPanel MNQProtectionPanel(ISeries<double> input )
		{
			return indicator.MNQProtectionPanel(input);
		}
	}
}

#endregion
