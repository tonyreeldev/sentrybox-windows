namespace SentryBox.Core.Monitor;

/// <summary>Los scripts de solo lectura del monitor: copiados tal cual de la versión de Mac.</summary>
public static class MonitorScripts
{
    /// <summary>Linux: sh (LC_ALL=C) que imprime «clave=valor» por línea.</summary>
    public static readonly string Linux = """"
LC_ALL=C; export LC_ALL
T=""; command -v timeout >/dev/null 2>&1 && T="timeout 3"
echo "os=$( . /etc/os-release 2>/dev/null; echo "${PRETTY_NAME:-Linux}")"
echo "kernel=$(uname -r)"
echo "uptime=$(cut -d' ' -f1 /proc/uptime)"
echo "load=$(cut -d' ' -f1-3 /proc/loadavg)"
echo "cores=$(grep -c ^processor /proc/cpuinfo)"
a=$(head -n 1 /proc/stat); sleep 0.5; b=$(head -n 1 /proc/stat)
printf '%s\n%s\n' "$a" "$b" | awk 'NR==1{for(i=2;i<=NF;i++)t1+=$i; i1=$5+$6} NR==2{for(i=2;i<=NF;i++)t2+=$i; i2=$5+$6} END{d=t2-t1; if(d>0) printf "cpu=%.1f\n",(1-(i2-i1)/d)*100; else print "cpu=0"}'
awk '/^MemTotal:/{print "mem_total_kb="$2} /^MemAvailable:/{print "mem_available_kb="$2} /^SwapTotal:/{print "swap_total_kb="$2} /^SwapFree:/{print "swap_free_kb="$2}' /proc/meminfo
X=""; df -kP -x tmpfs / >/dev/null 2>&1 && X="-x tmpfs -x devtmpfs -x overlay -x squashfs -x efivarfs"
$T df -kP $X 2>/dev/null | awk 'NR>1 && $1!~/^(tmpfs|devtmpfs|overlay|udev|none|shm|squashfs|efivarfs)$/ && $1!~/^\/dev\/loop/ {m=$6; for(i=7;i<=NF;i++) m=m" "$i; printf "disk=%s\t%s\t%s\t%s\n",$2,$3,$4,m}'
P=""
if command -v top >/dev/null 2>&1; then
P=$($T top -b -n 2 -d 0.5 -o %CPU -w 512 2>/dev/null | awk '/^ *PID /{f++; next} f==2 && NF>=12 && n<10 {r=$6; k=1; if(r~/m$/)k=1024; if(r~/g$/)k=1048576; if(r~/t$/)k=1073741824; sub(/[kmgt]$/,"",r); c=$12; for(i=13;i<=NF;i++) c=c" "$i; printf "proc=%s\t%s\t%d\t%s\n",$1,$9,r*k,c; n++}')
fi
if [ -n "$P" ]; then echo "$P"; echo "procsource=top"
else ps -eo pid=,pcpu=,rss=,comm= --sort=-pcpu 2>/dev/null | head -n 10 | awk '{c=$4; for(i=5;i<=NF;i++) c=c" "$i; printf "proc=%s\t%s\t%s\t%s\n",$1,$2,$3,c}'; echo "procsource=ps"
fi
"""".ReplaceLineEndings("\n");

    /// <summary>Windows: PowerShell 4+ (WS2012 R2), salida JSON.</summary>
    public static readonly string Windows = """"
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$o=Get-WmiObject Win32_OperatingSystem
$c=[int](Get-WmiObject Win32_Processor | Measure-Object NumberOfLogicalProcessors -Sum).Sum
if($c -lt 1){$c=1}
$q="Name='_Total'"
$a=Get-WmiObject Win32_PerfRawData_PerfOS_Processor -Filter $q
$t1=@{}; Get-Process -ErrorAction SilentlyContinue | ForEach-Object { if($_.TotalProcessorTime){$t1[$_.Id]=$_.TotalProcessorTime.TotalMilliseconds} }
Start-Sleep -Milliseconds 500
$b=Get-WmiObject Win32_PerfRawData_PerfOS_Processor -Filter $q
$dt=[double]($b.Timestamp_Sys100NS-$a.Timestamp_Sys100NS)
$cpu=0; if($dt -gt 0){$cpu=[math]::Round((1-[double]($b.PercentProcessorTime-$a.PercentProcessorTime)/$dt)*100,1)}
if($cpu -lt 0){$cpu=0}; if($cpu -gt 100){$cpu=100}
$ms=$dt/10000; if($ms -le 0){$ms=500}
$p=@(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.Id -ne 0 } | ForEach-Object { $d=0; if($_.TotalProcessorTime -and $t1.ContainsKey($_.Id)){$d=$_.TotalProcessorTime.TotalMilliseconds-$t1[$_.Id]}; New-Object PSObject -Property @{pid=$_.Id;name=$_.ProcessName;cpu=[math]::Round($d/($ms*$c)*100,1);mem=[int64]$_.WorkingSet64} } | Sort-Object cpu,mem -Descending | Select-Object -First 10)
$up=[int64]((Get-Date)-$o.ConvertToDateTime($o.LastBootUpTime)).TotalSeconds
$dk=@(Get-WmiObject Win32_LogicalDisk -Filter 'DriveType=3' | ForEach-Object { New-Object PSObject -Property @{name=$_.DeviceID;total=[int64]$_.Size;free=[int64]$_.FreeSpace} })
New-Object PSObject -Property @{os=([string]$o.Caption).Trim();cores=$c;cpu=$cpu;memTotalKB=[int64]$o.TotalVisibleMemorySize;memFreeKB=[int64]$o.FreePhysicalMemory;uptimeSec=$up;disks=$dk;procs=$p} | ConvertTo-Json -Compress
"""".ReplaceLineEndings("\n");
}
