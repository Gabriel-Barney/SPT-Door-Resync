# Run from PowerShell 7 in a fresh process. No game files are required.
$ErrorActionPreference = 'Stop'
# Measure optimized code consistently across processes, independent of background JIT promotion.
if ($env:DOTNET_TieredCompilation -ne '0') {
    $options = [Diagnostics.ProcessStartInfo]::new((Get-Process -Id $PID).Path)
    $options.UseShellExecute = $false
    $options.Environment['DOTNET_TieredCompilation'] = '0'
    foreach ($arg in @('-NoProfile', '-File', $PSCommandPath)) { $options.ArgumentList.Add($arg) }
    $child = [Diagnostics.Process]::Start($options)
    $child.WaitForExit()
    if ($child.ExitCode -ne 0) { throw 'Benchmark failed' }
    return
}
$source = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'DoorResync.cs')
function Get-Section([string]$start, [string]$end) {
    $a = $source.IndexOf($start)
    $b = $source.IndexOf($end, $a)
    if ($a -lt 0 -or $b -lt 0) { throw 'Benchmark source markers changed' }
    $source.Substring($a, $b - $a)
}
$history = Get-Section '    internal struct BatchHistory' '    [BepInPlugin'
$prepare = Get-Section '        // Host batch preparation' '        private void Receive('
$handler = Get-Section '        private void DoorChanged' '        private void Update()'
$code = @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
namespace DoorBenchmark {
enum EDoorState { None, Open, Shut, Locked }
class WorldInteractiveObject { public int NetId; }
class Door : WorldInteractiveObject {
    public EDoorState DoorState;
    public bool IsBroken, NoInteractionsAllowed, CanBeBreached, HasSkillRequirement;
    public bool Operatable = true;
    public string KeyId;
    public static implicit operator bool(Door d) { return d != null; }
}
class CompactDoorReport {
    public const int Limit = 64;
    public readonly int[] Id = new int[Limit];
    public byte Count; public int Round; public ulong OpenMask;
}
HISTORY
public class Bench {
    readonly List<Door> doors = new List<Door>();
    readonly Dictionary<int,int> indexById = new Dictionary<int,int>();
    readonly int[] sortedIds;
    readonly BatchHistory[] history;
    readonly CompactDoorReport emptyReport = new CompactDoorReport();
    int round, cursor;
    Bench(int n) {
        sortedIds = new int[n]; history = new BatchHistory[(n+63)/64];
        for(int i=0;i<n;i++) {
            sortedIds[i]=3*i+7; indexById[sortedIds[i]]=i;
            doors.Add(new Door { NetId=sortedIds[i], DoorState=EDoorState.Shut });
            history[i/64].NeedsRefresh=true;
        }
        for(int i=0;i<history.Length;i++) history[i].Doors=doors.GetRange(i*64,Math.Min(64,n-i*64)).ToArray();
    }
    HANDLER
    PREPARE
    // 0.3.2 prepared each report after reading all live doors in its batch.
    readonly CompactDoorReport baseline = new CompactDoorReport();
    CompactDoorReport Prepare032() {
        int start=cursor, count=Math.Min(64,doors.Count-start), batch=start/64;
        ulong eligible=0,open=0;
        for(int i=0;i<count;i++) {
            var d=doors[start+i]; if(!d || d.IsBroken) continue;
            var state=d.DoorState; if(!Ordinary(state)) continue;
            eligible|=1UL<<i; if(state==EDoorState.Open)open|=1UL<<i;
        }
        cursor+=count;
        ulong selected=history[batch].Select(eligible,open,((round-1+batch)&3)<2);
        Fill(baseline,start,count,selected,open);
        baseline.Round=round;
        return baseline;
    }
    long checksum;
    long Time(bool old=false) {
        var timer=Stopwatch.StartNew();
        for(int k=0;k<10000;k++) {
            round++; cursor=0;
                        while(cursor<doors.Count) {
                var p=old?Prepare032():Prepare();
                if(p.Count!=0) checksum+=p.Count+p.Round+p.Id[p.Count-1]+(long)p.OpenMask;
            }
        }
        return timer.ElapsedTicks;
    }
    static void Check(int n) {
        var x=new Bench(n); var rng=new Random(n);
        var prev=new EDoorState[n]; var left=new int[n];
        for(x.round=1;x.round<=100;x.round++) {
            foreach(var d in x.doors) {
                if(rng.Next(10)!=0) continue;
                var old=d.DoorState;
                d.DoorState=(EDoorState)(((int)old+1+rng.Next(2))%3);
                d.IsBroken=rng.Next(12)==0;
                x.DoorChanged(d,old,d.DoorState);
            }
            x.cursor=0;
            while(x.cursor<n) {
                int start=x.cursor; var outbound=x.Prepare(); int count=0; ulong open=0;
                for(int i=start;i<x.cursor;i++) {
                    var d=x.doors[i]; var state=d.IsBroken?EDoorState.None:d.DoorState;
                    if(state==EDoorState.None){prev[i]=state;left[i]=0;continue;}
                    if(state!=prev[i]){prev[i]=state;left[i]=3;}
                    if(left[i]==0 && ((x.round-1+start/64)&3)>=2)continue;
                    if(left[i]>0)left[i]--;
                    if(state==EDoorState.Open)open|=1UL<<count;
                    if(outbound.Id[count++]!=d.NetId)throw new Exception("ID mismatch");
                }
                if(outbound.Count!=count || outbound.OpenMask!=open)throw new Exception("state mismatch");
            }
        }
    }
    public static void Run() {
        var d=new Door { DoorState=EDoorState.Shut };
        if(!CanRegister(d))throw new Exception("ordinary door excluded");
        d.Operatable=false; if(CanRegister(d))throw new Exception("static prop admitted");
        d.Operatable=true; d.NoInteractionsAllowed=true;
        if(CanRegister(d))throw new Exception("interaction-disabled door admitted");
        d.NoInteractionsAllowed=false; d.DoorState=EDoorState.Locked;
        if(CanRegister(d))throw new Exception("unopenable locked door admitted");
        d.KeyId="test-key"; if(!CanRegister(d))throw new Exception("key door excluded");
        d.KeyId=null; d.CanBeBreached=true; if(!CanRegister(d))throw new Exception("breachable door excluded");
        d.CanBeBreached=false; d.HasSkillRequirement=true; if(!CanRegister(d))throw new Exception("skill door excluded");
        d.IsBroken=true; if(CanRegister(d))throw new Exception("broken door admitted");
        for(int n=1;n<=128;n++) Check(n);
        var silent=new Bench(1);
        silent.round=1;silent.Prepare();silent.doors[0].IsBroken=true;
        for(int i=2;i<=17;i++){silent.cursor=0;silent.round=i;var packet=silent.Prepare();
            if(i>=16 && packet.Count!=0)throw new Exception("missed silent change");}
        var x=new Bench(512);var old=new Bench(512);
        var warmup=Stopwatch.StartNew();
        while(warmup.ElapsedMilliseconds<1000) {x.Time();old.Time(true);}
        var ms=new double[11];var prev=new double[11];
        for(int i=0;i<ms.Length;i++) {
            if(i%2==0){ms[i]=x.Time();prev[i]=old.Time(true);}
            else{prev[i]=old.Time(true);ms[i]=x.Time();}
        }
        if(x.checksum!=old.checksum)throw new Exception("different benchmark outputs");
        Array.Sort(ms);Array.Sort(prev);
        double scale=1000.0/Stopwatch.Frequency;
        Console.WriteLine("512 stable doors, 10,000 sweeps: v0.3.2 median {0:F3} ms; current median {1:F3} ms (range {2:F3} to {3:F3}, 11 samples)",prev[5]*scale,ms[5]*scale,ms[0]*scale,ms[10]*scale);
        Console.WriteLine("19,200 changing-door batch comparisons and silent-change recovery passed.");
    }
}}
'@
Add-Type -TypeDefinition ($code.Replace('HISTORY',$history).Replace('HANDLER',$handler).Replace('PREPARE',$prepare)) -CompilerOptions '/optimize+'
[DoorBenchmark.Bench]::Run()
