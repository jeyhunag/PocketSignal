#property version "1.01"
#property indicator_chart_window
#property indicator_buffers 5
#property indicator_plots 5
#property indicator_type1 DRAW_ARROW
#property indicator_type2 DRAW_ARROW
#property indicator_type3 DRAW_LINE
#property indicator_type4 DRAW_LINE
#property indicator_type5 DRAW_LINE
#property indicator_color1 clrLimeGreen
#property indicator_color2 clrTomato
#property indicator_color3 clrSilver
#property indicator_color4 clrGold
#property indicator_color5 clrCrimson
#property indicator_label1 "BUY"
#property indicator_label2 "SELL"
#property indicator_label3 "EMA 50"
#property indicator_label4 "EMA 100"
#property indicator_label5 "EMA 200"

int OnCalculate(const int rates_total,
                const int prev_calculated,
                const datetime &time[],
                const double &open[],
                const double &high[],
                const double &low[],
                const double &close[],
                const long &tick_volume[],
                const long &volume[],
                const int &spread[])
{
   return CalculateSignals(rates_total,prev_calculated,time,open,high,low,close);
}

input double GoldTrigger=1.0;       // Gold: price distance beyond wick
input double GoldStop=15.0;         // Gold: price distance from entry
input double ForexTriggerPips=1.0;
input double ForexStopPips=15.0;
input double CustomUnit=0;          // 0 = automatic, otherwise price per unit
input double MinTargetUnits=2.0;    // Gold dollars or FX pips
input int PivotWidth=2;
input int Lookback=60;
input double MinBodyPercent=50;
input int HistoryBars=500;
input bool EmaContinuation=true;
input bool Popup=true;
input bool Sound=true;
input bool MobilePush=false;

double buy[],sell[],fast[],medium[],slow[],wr[];
int handles[9],wpr=INVALID_HANDLE;
int periods[3]={50,100,200};
ENUM_TIMEFRAMES frames[3];
double gap,stopDistance,minRoom,tickSize;
string prefix="BH1_";
datetime lastAlert=0;

string Price(double p){return DoubleToString(p,_Digits);}
double Snap(double p){return NormalizeDouble(MathRound(p/tickSize)*tickSize,_Digits);}
string TF(ENUM_TIMEFRAMES tf){return StringSubstr(EnumToString(tf),7);}

int OnInit()
{
   ArrayInitialize(handles,INVALID_HANDLE);
   if(PivotWidth<1 || PivotWidth>20 || Lookback<3*PivotWidth+3 || Lookback>500 ||
      HistoryBars<1 || HistoryBars>10000 ||
      MinBodyPercent<=0 || MinBodyPercent>100 || GoldTrigger<=0 || GoldStop<=0 ||
      ForexTriggerPips<=0 || ForexStopPips<=0 || MinTargetUnits<0 || CustomUnit<0)
      return INIT_PARAMETERS_INCORRECT;
   string name=_Symbol;
   StringToUpper(name);
   bool gold=StringFind(name,"XAU")>=0 || StringFind(name,"GOLD")>=0;
   double unit=gold ? 1.0 : ((_Digits==3 || _Digits==5) ? 10*_Point : _Point);
   if(CustomUnit>0) unit=CustomUnit;
   tickSize=SymbolInfoDouble(_Symbol,SYMBOL_TRADE_TICK_SIZE);
   if(tickSize<=0) tickSize=_Point;
   gap=MathMax(tickSize,Snap(unit*(gold ? GoldTrigger : ForexTriggerPips)));
   stopDistance=MathMax(tickSize,Snap(unit*(gold ? GoldStop : ForexStopPips)));
   minRoom=unit*MinTargetUnits;
   SetIndexBuffer(0,buy,INDICATOR_DATA);
   SetIndexBuffer(1,sell,INDICATOR_DATA);
   SetIndexBuffer(2,fast,INDICATOR_DATA);
   SetIndexBuffer(3,medium,INDICATOR_DATA);
   SetIndexBuffer(4,slow,INDICATOR_DATA);
   ArraySetAsSeries(buy,true); ArraySetAsSeries(sell,true);
   ArraySetAsSeries(fast,true); ArraySetAsSeries(medium,true);
   ArraySetAsSeries(slow,true); ArraySetAsSeries(wr,true);
   PlotIndexSetInteger(0,PLOT_ARROW,233);
   PlotIndexSetInteger(1,PLOT_ARROW,234);
   PlotIndexSetInteger(0,PLOT_ARROW_SHIFT,12);
   PlotIndexSetInteger(1,PLOT_ARROW_SHIFT,-12);
   IndicatorSetString(INDICATOR_SHORTNAME,"Bahali Heyat "+_Symbol+" "+TF(_Period));
   frames[0]=_Period;
   frames[1]=_Period==PERIOD_M15 ? PERIOD_M30 : PERIOD_M15;
   frames[2]=_Period==PERIOD_H1 ? PERIOD_M30 : PERIOD_H1;
   wpr=iWPR(_Symbol,_Period,14);
   if(wpr==INVALID_HANDLE) return INIT_FAILED;
   for(int f=0;f<3;f++)
      for(int j=0;j<3;j++)
      {
         int k=3*f+j;
         handles[k]=iMA(_Symbol,frames[f],periods[j],0,MODE_EMA,PRICE_CLOSE);
         if(handles[k]==INVALID_HANDLE) return INIT_FAILED;
      }
   return INIT_SUCCEEDED;
}

void OnDeinit(const int reason)
{
   ObjectsDeleteAll(0,prefix);
   if(wpr!=INVALID_HANDLE) IndicatorRelease(wpr);
   for(int i=0;i<9;i++) if(handles[i]!=INVALID_HANDLE) IndicatorRelease(handles[i]);
}

struct Setup
{
   int side,first,second,broken;
   double trigger;
   bool continuation;
};

// Series index 0 is forming. Both pivot wings precede the break.
bool FindSetup(const int bar,const int side,const double &edge[],const double &op[],
               const double &cl[],const double &hi[],const double &lo[],Setup &s)
{
   int b=bar+1;
   double level=Snap(edge[b]+side*gap);
   double body=side*(cl[b]-op[b]);
   if(body<=0 || body*100<MinBodyPercent*(hi[b]-lo[b])) return false;
   int recent=-1,older=-1;
   for(int i=b+PivotWidth+1;i<=b+Lookback;i++)
   {
      bool pivot=true;
      for(int j=1;j<=PivotWidth;j++)
         if(side*edge[i]<=side*edge[i-j] || side*edge[i]<=side*edge[i+j])
         { pivot=false; break; }
      if(!pivot) continue;
      if(recent<0) recent=i;
      else { older=i; break; }
   }
   if(older<0 || side*(edge[older]-edge[recent])<=0) return false;
   double slope=(edge[recent]-edge[older])/(older-recent);
   double line=edge[recent]+slope*(recent-b);
   if(side*(op[b]-line)>0 || side*(cl[b]-line)<=0) return false;
   bool broken=false,turn=false;
   for(int i=older-1;i>=b;i--)
   {
      if(i>b && side*(cl[i]-edge[recent]-slope*(recent-i))>0)
      { broken=true; break; }
      if(side>0 ? (wr[i+1]<=-85 && wr[i]>-85) : (wr[i+1]>=-15 && wr[i]<-15))
         turn=true;
   }
   if(broken) return false;
   bool cross=side*(op[b]-fast[b])<=0 && side*(cl[b]-fast[b])>0;
   if(!turn && !(EmaContinuation && cross)) return false;
   s.first=older; s.second=recent; s.broken=b; s.side=side;
   s.trigger=level; s.continuation=!turn;
   return true;
}

// Keep the most recent break in each direction until its first crossing.
// Offsets advance only when a new chart bar starts.
void Advance(Setup &pending,const double &edge[],int bar)
{
   if(pending.side==0) return;
   if(pending.side*(edge[bar+1]-pending.trigger)>=0)
   {
      pending.side=0;
      return;
   }
   pending.first++;
   pending.second++;
   pending.broken++;
}

// Use only EMA values known at the opening time of the trigger bar.
bool Target(datetime when,int side,double entry,double &tp,string &source)
{
   double best=DBL_MAX,value[1];
   tp=0;
   for(int f=0;f<3;f++)
   {
      int shift=iBarShift(_Symbol,frames[f],when,false);
      if(shift<0) return false;
      for(int j=0;j<3;j++)
      {
         int h=handles[3*f+j];
         if(BarsCalculated(h)<shift+periods[j]+1 ||
            CopyBuffer(h,0,shift+1,1,value)!=1 || value[0]==EMPTY_VALUE) return false;
         double distance=side*(Snap(value[0])-entry);
         if(distance>0 && distance<best)
         {
            best=distance; tp=Snap(value[0]);
            source=TF(frames[f])+" EMA"+IntegerToString(periods[j]);
         }
      }
   }
   return true;
}

void Horizontal(string key,double price,color shade)
{
   string id=prefix+key;
   ObjectCreate(0,id,OBJ_HLINE,0,0,price);
   ObjectSetDouble(0,id,OBJPROP_PRICE,price);
   ObjectSetInteger(0,id,OBJPROP_COLOR,shade);
   ObjectSetInteger(0,id,OBJPROP_STYLE,STYLE_DASH);
   ObjectSetString(0,id,OBJPROP_TEXT,key+" "+Price(price));
}

void Trend(const Setup &s,const datetime &times[],const double &edge[],int bar)
{
   string id=prefix+"Trend";
   double end=edge[s.second]+(edge[s.second]-edge[s.first])*(s.second-bar)/(s.first-s.second);
   ObjectCreate(0,id,OBJ_TREND,0,times[s.first],edge[s.first],times[bar],end);
   ObjectSetInteger(0,id,OBJPROP_COLOR,clrGold);
   ObjectSetInteger(0,id,OBJPROP_WIDTH,2);
   ObjectSetInteger(0,id,OBJPROP_RAY_RIGHT,false);
}

void Panel(string msg)
{
   string id=prefix+"Status";
   if(ObjectFind(0,id)<0)
   {
      ObjectCreate(0,id,OBJ_LABEL,0,0,0);
      ObjectSetInteger(0,id,OBJPROP_XDISTANCE,10);
      ObjectSetInteger(0,id,OBJPROP_YDISTANCE,24);
      ObjectSetInteger(0,id,OBJPROP_COLOR,clrDeepSkyBlue);
      ObjectSetInteger(0,id,OBJPROP_FONTSIZE,10);
   }
   ObjectSetString(0,id,OBJPROP_TEXT,msg);
}

bool ReadLine(int handle,int count,double &dest[])
{
   double values[];
   ArraySetAsSeries(values,true);
   if(CopyBuffer(handle,0,0,count,values)!=count) return false;
   for(int i=0;i<count;i++) dest[i]=values[i];
   return true;
}

int CalculateSignals(const int total,const int previous,const datetime &time[],
                const double &open[],const double &high[],const double &low[],
                const double &close[])
{
   ArraySetAsSeries(time,true); ArraySetAsSeries(open,true);
   ArraySetAsSeries(high,true); ArraySetAsSeries(low,true); ArraySetAsSeries(close,true);
   int reserve=1+Lookback+PivotWidth+215;
   if(total<=reserve)
   {
      Panel("Bahali Heyat | Waiting for history");
      return 0;
   }
   static datetime seen=0;
   bool reset=previous==0 || previous>total;
   bool fresh=seen!=time[0];
   if(reset)
   {
      ArrayInitialize(buy,EMPTY_VALUE); ArrayInitialize(sell,EMPTY_VALUE);
      ArrayInitialize(fast,EMPTY_VALUE); ArrayInitialize(medium,EMPTY_VALUE);
      ArrayInitialize(slow,EMPTY_VALUE);
   }
   int start=reset ? MathMin(HistoryBars,total-reserve-1) :
             MathMin(total-reserve-1,MathMax(total-previous,fresh ? 1 : 0));
   int count=start+reserve;
   if(!reset && (fresh || start>0))
   {
      for(int k=HistoryBars+1;k<total && k<=HistoryBars+start;k++)
      { buy[k]=EMPTY_VALUE; sell[k]=EMPTY_VALUE; }
   }
   if(CopyBuffer(wpr,0,0,count,wr)!=count ||
      !ReadLine(handles[0],count,fast) ||
      !ReadLine(handles[1],count,medium) ||
      !ReadLine(handles[2],count,slow))
   {
      Panel("Bahali Heyat | Loading EMA / WPR");
      return 0;
   }
   for(int h=3;h<9;h++)
   {
      if(BarsCalculated(handles[h])<periods[h%3]+1)
      {
         Panel("Bahali Heyat | Loading M15 / M30 / H1");
         return 0;
      }
   }
   if(reset || fresh)
   {
      ObjectDelete(0,prefix+"Trend");
      ObjectDelete(0,prefix+"Entry");
      ObjectDelete(0,prefix+"SL");
      ObjectDelete(0,prefix+"TP");
   }
   string title=_Symbol+" "+TF(_Period);
   string status=title+" | WPR "+DoubleToString(wr[0],1)+" | WAIT";
   static Setup up,down;
   if(reset)
   {
      up.side=0;
      down.side=0;
   }
   // Replay history once. On subsequent ticks retain the current setup.
   int oldest=reset ? start : (fresh ? MathMax(0,start-1) : 0);
   for(int bar=oldest;bar>=0 && !IsStopped();bar--)
   {
      buy[bar]=EMPTY_VALUE; sell[bar]=EMPTY_VALUE;
      if(reset || fresh)
      {
         Advance(up,high,bar);
         Advance(down,low,bar);
         Setup candidate;
         if(FindSetup(bar,1,high,open,close,high,low,candidate)) up=candidate;
         if(FindSetup(bar,-1,low,open,close,high,low,candidate)) down=candidate;
      }
      bool hasBuy=up.side!=0,hasSell=down.side!=0;
      bool crossedBuy=hasBuy && high[bar]>=up.trigger;
      bool crossedSell=hasSell && low[bar]<=down.trigger;
      if(!hasBuy && !hasSell) continue;
      if(crossedBuy && crossedSell)
      {
         if(bar==0) status=title+" | WAIT: both directions";
         continue;
      }
      bool longSide=crossedBuy || (!crossedSell && hasBuy && (!hasSell || up.broken<=down.broken));
      Setup s;
      if(longSide) s=up; else s=down;
      string direction=longSide ? "BUY" : "SELL";
      if(bar==0)
      {
         if(s.first>=total) ObjectDelete(0,prefix+"Trend");
         else if(longSide) Trend(s,time,high,bar);
         else Trend(s,time,low,bar);
      }
      if(!crossedBuy && !crossedSell)
      {
         if(bar==0) status=title+" | WAIT "+direction+" "+Price(s.trigger);
         continue;
      }
      double entry=longSide ? MathMax(open[bar],s.trigger) : MathMin(open[bar],s.trigger);
      double sl=Snap(entry-s.side*stopDistance);
      double tp=0;
      string source="";
      if(!Target(time[bar],s.side,entry,tp,source))
      {
         if(bar==0) { Panel(title+" | Loading timeframes"); return 0; }
         continue;
      }
      if(tp<=0 || sl<=0 || MathAbs(tp-entry)<minRoom)
      {
         if(bar==0) status=title+" | WAIT: EMA target";
         continue;
      }
      if(longSide) buy[bar]=entry; else sell[bar]=entry;
      if(bar!=0) continue;
      status=title+" "+direction+" "+Price(entry)+" SL "+Price(sl)+" TP "+Price(tp)+" "+source;
      if(s.continuation) status+=" EMA continuation";
      Horizontal("Entry",entry,clrDeepSkyBlue);
      Horizontal("SL",sl,clrTomato);
      Horizontal("TP",tp,clrLimeGreen);
      if(!reset && lastAlert!=time[0] && s.side*(close[0]-s.trigger)>=0)
      {
         lastAlert=time[0];
         if(Popup) Alert(status);
         if(Sound) PlaySound("alert.wav");
         if(MobilePush && !SendNotification(status)) Print("Push error ",GetLastError());
      }
      if(reset) lastAlert=time[0];
   }
   seen=time[0];
   Panel(status);
   return total;
}

// End of BahaliHeyat 1.01
