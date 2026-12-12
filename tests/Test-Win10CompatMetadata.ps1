$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$exePath = Join-Path $repoRoot 'build\Kora.exe'
if (-not (Test-Path -LiteralPath $exePath -PathType Leaf)) {
    throw "Missing build artifact: $exePath (run build.ps1 first)."
}

# Pure C# ECMA-335 PE/CLI metadata TypeRef reader (zero external dependencies)
Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

public static class CliMetadataVerifier
{
    public static Dictionary<string, string> ReadTypeRefScopes(string pePath)
    {
        byte[] data = File.ReadAllBytes(pePath);
        uint peOff = BitConverter.ToUInt32(data, 0x3C);
        uint optOff = peOff + 24;
        ushort magic = BitConverter.ToUInt16(data, (int)optOff);
        uint ddOff = optOff + (magic == 0x20B ? 112u : 96u);
        ushort numSec = BitConverter.ToUInt16(data, (int)(peOff + 6));
        ushort optSz = BitConverter.ToUInt16(data, (int)(peOff + 20));
        uint secOff = optOff + optSz;

        uint[] secVa = new uint[numSec];
        uint[] secSz = new uint[numSec];
        uint[] secRo = new uint[numSec];
        for (int i = 0; i < numSec; i++)
        {
            int s = (int)(secOff + i * 40);
            uint vsz = BitConverter.ToUInt32(data, s + 8);
            uint va = BitConverter.ToUInt32(data, s + 12);
            uint rsz = BitConverter.ToUInt32(data, s + 16);
            uint ro = BitConverter.ToUInt32(data, s + 20);
            secVa[i] = va;
            secSz[i] = Math.Max(vsz, rsz);
            secRo[i] = ro;
        }

        Func<uint, int> rvaToOff = delegate(uint rva)
        {
            for (int i = 0; i < numSec; i++)
            {
                if (rva >= secVa[i] && rva < secVa[i] + secSz[i])
                    return (int)(secRo[i] + (rva - secVa[i]));
            }
            throw new InvalidOperationException("Unmapped RVA: 0x" + rva.ToString("X"));
        };

        uint cliRva = BitConverter.ToUInt32(data, (int)(ddOff + 14 * 8));
        int cliOff = rvaToOff(cliRva);
        uint mdRva = BitConverter.ToUInt32(data, cliOff + 8);
        int mdOff = rvaToOff(mdRva);
        uint verLen = BitConverter.ToUInt32(data, mdOff + 12);
        int pos = mdOff + 16 + (int)((verLen + 3) & ~3u) + 2;
        ushort numStreams = BitConverter.ToUInt16(data, pos);
        pos += 2;

        int strOff = -1;
        int tblOff = -1;
        for (int i = 0; i < numStreams; i++)
        {
            int soff = (int)BitConverter.ToUInt32(data, pos);
            pos += 8;
            int end = pos;
            while (data[end] != 0) end++;
            string name = Encoding.ASCII.GetString(data, pos, end - pos);
            pos = (end + 4) & ~3;
            if (name == "#Strings") strOff = mdOff + soff;
            else if (name == "#~") tblOff = mdOff + soff;
        }
        if (strOff < 0 || tblOff < 0)
            throw new InvalidOperationException("Missing #Strings or #~ metadata stream.");

        Func<int, string> getStr = delegate(int idx)
        {
            if (idx == 0) return "";
            int start = strOff + idx;
            int end = start;
            while (data[end] != 0) end++;
            return Encoding.UTF8.GetString(data, start, end - start);
        };

        byte heapSz = data[tblOff + 6];
        ulong valid = BitConverter.ToUInt64(data, tblOff + 8);
        int strSz = (heapSz & 1) != 0 ? 4 : 2;
        int guidSz = (heapSz & 2) != 0 ? 4 : 2;
        int blobSz = (heapSz & 4) != 0 ? 4 : 2;

        uint[] rows = new uint[64];
        int p = tblOff + 24;
        for (int tid = 0; tid < 64; tid++)
        {
            if (((valid >> tid) & 1UL) != 0)
            {
                rows[tid] = BitConverter.ToUInt32(data, p);
                p += 4;
            }
        }

        Func<int[], int, int> idxSz = delegate(int[] tids, int tb)
        {
            uint mx = 0;
            for (int i = 0; i < tids.Length; i++)
                if (rows[tids[i]] > mx) mx = rows[tids[i]];
            return mx >= (1u << (16 - tb)) ? 4 : 2;
        };
        Func<int, int> tblSz = delegate(int t) { return rows[t] >= 65536u ? 4 : 2; };

        int resScopeSz = idxSz(new int[] { 0x00, 0x1A, 0x23, 0x01 }, 2);
        int tdor = idxSz(new int[] { 0x02, 0x01, 0x1B }, 2);
        int hc = idxSz(new int[] { 0x04, 0x08, 0x17 }, 2);
        int hca = idxSz(new int[] { 0x06,0x04,0x01,0x02,0x08,0x09,0x0A,0x00,0x0E,0x17,0x14,0x11,0x1A,0x1B,0x20,0x23,0x26,0x27,0x28,0x2A,0x2C,0x2B }, 5);
        int hfm = idxSz(new int[] { 0x04, 0x08 }, 1);
        int hds = idxSz(new int[] { 0x02, 0x06, 0x20 }, 2);
        int mrp = idxSz(new int[] { 0x02, 0x01, 0x1A, 0x06, 0x1B }, 3);
        int hs = idxSz(new int[] { 0x14, 0x17 }, 1);
        int mdor = idxSz(new int[] { 0x06, 0x0A }, 1);
        int mf = idxSz(new int[] { 0x04, 0x06 }, 1);
        int impl = idxSz(new int[] { 0x26, 0x23, 0x27 }, 2);
        int cat = idxSz(new int[] { 0x06, 0x0A }, 3);

        var rowSz = new Dictionary<int, int>
        {
            { 0x00, 2 + strSz + 3 * guidSz },
            { 0x01, resScopeSz + 2 * strSz },
            { 0x02, 4 + 2 * strSz + tdor + tblSz(0x04) + tblSz(0x06) },
            { 0x04, 2 + strSz + blobSz },
            { 0x06, 4 + 2 + 2 + strSz + blobSz + tblSz(0x08) },
            { 0x08, 2 + 2 + strSz },
            { 0x09, tblSz(0x02) + tdor },
            { 0x0A, mrp + strSz + blobSz },
            { 0x0B, 2 + hc + blobSz },
            { 0x0C, hca + cat + blobSz },
            { 0x0D, hfm + blobSz },
            { 0x0E, 2 + hds + blobSz },
            { 0x0F, 2 + 4 + tblSz(0x02) },
            { 0x10, 4 + tblSz(0x04) },
            { 0x11, blobSz },
            { 0x12, tblSz(0x02) + tblSz(0x14) },
            { 0x14, 2 + strSz + tdor },
            { 0x15, tblSz(0x02) + tblSz(0x17) },
            { 0x17, 2 + strSz + blobSz },
            { 0x18, 2 + tblSz(0x06) + hs },
            { 0x19, tblSz(0x02) + 2 * mdor },
            { 0x1A, strSz },
            { 0x1B, blobSz },
            { 0x1C, 2 + mf + strSz + tblSz(0x1A) },
            { 0x1D, 4 + tblSz(0x04) },
            { 0x20, 4 + 8 + 4 + blobSz + 2 * strSz },
            { 0x23, 8 + 4 + blobSz + 2 * strSz + blobSz },
            { 0x26, 4 + strSz + blobSz },
            { 0x27, 4 + 4 + 2 * strSz + impl }
        };

        var offsets = new Dictionary<int, int>();
        int cur = p;
        for (int tid = 0; tid < 64; tid++)
        {
            if (rows[tid] > 0)
            {
                offsets[tid] = cur;
                int rsz;
                if (!rowSz.TryGetValue(tid, out rsz)) break;
                cur += (int)rows[tid] * rsz;
            }
        }

        Func<int, int, int> readIdx = delegate(int off, int sz)
        {
            return sz == 4 ? (int)BitConverter.ToUInt32(data, off) : BitConverter.ToUInt16(data, off);
        };

        var aref = new Dictionary<int, string>();
        if (offsets.ContainsKey(0x23))
        {
            int abase = offsets[0x23];
            int arsz = rowSz[0x23];
            for (int i = 0; i < (int)rows[0x23]; i++)
            {
                int o = abase + i * arsz + 12 + blobSz;
                aref[i + 1] = getStr(readIdx(o, strSz));
            }
        }

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (offsets.ContainsKey(0x01))
        {
            int tbase = offsets[0x01];
            int trsz = rowSz[0x01];
            for (int i = 0; i < (int)rows[0x01]; i++)
            {
                int o = tbase + i * trsz;
                int rs = readIdx(o, resScopeSz);
                string nm = getStr(readIdx(o + resScopeSz, strSz));
                string ns = getStr(readIdx(o + resScopeSz + strSz, strSz));
                if ((rs & 3) == 2)
                {
                    string scope;
                    if (aref.TryGetValue(rs >> 2, out scope))
                        result[ns + "." + nm] = scope;
                }
            }
        }
        return result;
    }
}
"@

$scopes = [CliMetadataVerifier]::ReadTypeRefScopes($exePath)

$mustBeProvider = @(
    'System.Windows.Automation.Provider.IRawElementProviderSimple',
    'System.Windows.Automation.Provider.ProviderOptions',
    'System.Windows.Automation.Provider.IRawElementProviderFragment',
    'System.Windows.Automation.Provider.IRawElementProviderFragmentRoot',
    'System.Windows.Automation.Provider.AutomationInteropProvider'
)

foreach ($fq in $mustBeProvider) {
    if (-not $scopes.ContainsKey($fq)) {
        throw "Expected TypeRef '$fq' not found in $exePath."
    }
    $actual = $scopes[$fq]
    if ($actual -ne 'UIAutomationProvider') {
        throw "WIN10 COMPAT REGRESSION: '$fq' resolved to [$actual] instead of [UIAutomationProvider] (will throw TypeLoadException on Win10 .NET 4.8.0)!"
    }
}

# Also verify live instantiation of MesoSidebar on the current runtime (verifies 4.8.1 forward-compat too)
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$asm = [System.Reflection.Assembly]::LoadFrom($exePath)
$sbType = $asm.GetType('PcActivityMonitor.MesoSidebar', $true)
$sb = [Activator]::CreateInstance($sbType, $true)
$sb.Dispose()

Write-Host "PASS: Verified Win10 (.NET 4.8.0) & Win11 (.NET 4.8.1) UIAutomationProvider TypeRef bindings and MesoSidebar instantiation."
