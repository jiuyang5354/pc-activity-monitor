using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace PcActivityMonitor
{
    internal static class BrandAsset
    {
        public const string AppName = "Kora";
        public const string AppSubtitle = "桌面设备与实时监控";

        private static readonly object LogoLock = new object();
        private static Bitmap _logoBitmap;

        // Reconstructed Kora v3.3 Warm Obsidian + Ceramic Ivory Mobius + Acid-Lime (#CDF23C) Core (128x128 PNG)
        private const string LogoPngBase64 =
            "iVBORw0KGgoAAAANSUhEUgAAAIAAAACACAYAAADDPmHLAAA9j0lEQVR42u29ebxdVZUu+o25mt2e/iQhISQ0IXQJrQomgIggigoF" +
            "WHXhWipl+65leUtKEEUQFK6KlmBTr+pqee8tm1et0tiAlkAViYAN0oQEkgCSkI6cdvd7NXOO98dq9lp7r7Wbk6D1Xnny2zn77Hat" +
            "Nb7RzDG+MSbw+5/f//z+5/c/v//5T/pDv+PvpN+LAADAKff/fwEAAiCC29KlSzXXdYWUUoyOcvj9c3MAEYUnPzs7y31eHP4PqEQd" +
            "IB8fBwHj3gEzx95DRKxpmpqamlIAJAAVufH/FwEQCN2YmJgwcjnHmJ9Xolqtsn9C0ROjtvfEAAOAslkIIEvZbJYyGSYgSxlm4kxw" +
            "IbPhRc1kDvKZWAAygGXFHyTyjr/Z9ARIZHGzifA30ORmMzzPdoFGz5/bz79YBAkxrAzDcGZmZhwAzssFhoMNAAFAn5iYyNi2bVYq" +
            "FfgHTgAKK1cum1i58oil4+OjS/PZzBJdNyY0IYZJoEgk8mDOAZRlYhMMA2ADzLoCNDA0MAuABQMEBjFAABOzdx7MAMAUXieOXjEG" +
            "q6jZaD2pIvc59iblfybA7GGXmZhZgQEQg5mZGWDvLpjAihmKwRIMyYBLgMPMDphtBppgNBS4rqSsKsVlV6kZu2m9VK5W9u7bN713" +
            "ampqBkDNF7gYGhqCaZr2zMyMBcD1r+l/KAAIAPrY2Fhubm7O8A/SWLVy5fKTT1178vBw8XRN109USh3h2M4iKaXmui5c14UrXbiu" +
            "hJTBTUEpBVYKihnM/m/FgYDBHL8fEX5LpYLHU4Qbvi/22pT7HL47/lkRkFFEnYk8HBJ5fxAIJAhEBCEIggSEEBCagCYENE2Dpmkg" +
            "ElLXtSkS4jdKyifr9ebPd7z4wuN79kzv8q2APjY25szNzTUOFhDoILxfm5iYyM3MzGT8gxq79OILz5ycnLiIwWdaTeuQaq2GcrmM" +
            "Wq0Oy7IgpVRKKY5+DIV6S8FBEYKL2ZJFzGpycJERAAKUKKhe9wcBg/+G8HDY+z4GAMUxYESPxcOsJy/PEsVfSyRIaEIYho5cNot8" +
            "PodMNgvTMPYRxMZypXL3L3712EYAc76VtWZmZhp+zMC/CwAIAObSpcXi3r1VF8DIFf/l0j8YHR2+stlonjw7N4epqWnUajVWSiki" +
            "QUIIEsJTC6K0cJiDC9Yp8FjIx51/Jz6XfL8XMAYAA9rBgMTvblmNAOIxK8IM36NAScXMzCSEyGYzNDI8hGKxCMMwH683G//n4Yd/" +
            "dSeAUrFY1KvVahWAvVBrsFAAaBMTE3nLmslWq5AXvekNr1t+2NJrGo3GK3bv3oOpqWl2XVdpmi6EEJ60OXLCfQTy7cKNXOM2K9BL" +
            "6P0I+8DA0B8AUp5LcStEFLhAlkopjYQYHh6miYkxGKb5q9m50q2PP77pviKgVYEmgLpvDV5WABAAfWRkpFAqlXQAxfdc+bZrhC7+" +
            "r927dtOu3XslsyJd1wWRADMfwHK4PxBw2wtTAdE3GDrjB444+/7BgGR30P5cLFhldP5iEAjMDCmlAhGPj49p4+NjzEr9zYaf/eJW" +
            "ANWREbilEmq+G+aXAwAEQB8eHh4ql8ti1aqVh51/3mu/0qg31m/Z8gw3Gk02DF0QUdx8U/cv4Q65J1gDTnMFnX8Pcn8wbR/UNfQJ" +
            "gHbt7wKI4K6UrjINk5YtW0qGaf5sy9Pb/2x6evrF4WGochmVQUCgDQAAwxe+tmbNmqPPPefMb89Mz56yadMWl1lpuq7HRU1eAEd9" +
            "oMqLlrtgkhL+bP3XmXWhiKel9OQjdf3s31H6jHs/pQkiqRTNzZfcjGkcfuihh7zWcdWG6enKPABjkBVCvwAwRkZGCq5bzqxYcdRh" +
            "r3vtum/v2/fS6q1bt7mGoesUl2BPre8NBOoq8EQZ9JAcpb+pz5weLchkvlwIIRAEkSiVK66uaYsOOWTR2fWG9dN6vV73A3TZDwi0" +
            "PkGSLxRE0bK0wqUXv/Ebs7OzJz6zdbubMU2943TpwE6c0D8IeluBLjIdRPYLkjIfHFPA3T+NhBCVatU1TWPRkiWLTpqamvmBaZrk" +
            "uq7qxxVofSz1suPjuZHZ2Qb/18svu16xfMumTZtdwzAOuvD7B0GKIKm7kKgPd9LVmBw018BdocIDgkIIIarVqlssFFYsXjRZ2Pni" +
            "rgdyuVzGdV2nV55A63E6ZqFQGC6X6+Lcc888d8niyZuefHKzYrAWX8n7Wti3ytBBA0Hnc9SZRcIAn0MLq/gcmP0/KCl+qtfqamR0" +
            "5JRcLvvE/v1TvykUCrrjOE43VyB6WIeclDJnmuboqiOPuGbXrt2i2WyS5mVzEtSrT8F3Rn4D+O0kbR3wcyg50KSF1vte5mCA041A" +
            "+CARkeu6VJqfF+NjI9eYpjkqpcwByHVTdNFN+8fHxwvNZlO94Q3nXuTYztpdu/Yow9BF0vq+pwiohYFYrEfUVYD9ROqUYub78vWJ" +
            "gu/i0vp97IA0fJCqdwsRQghRKleUdOXaVUceflGz2VS5XK4AwEwTURoAdADZWq2WNQxjfMnkxDt27d7tZ8BpcFtIycafoo91WTNS" +
            "2hWmhcQV/Wk8/UejiXR7OGIVmBmlcpnz+ew7DMMYV0plAWR9mfYFAF/7c3nLsvjss1+93nHd46amplnXdTEYmimu8f04COqCMWoD" +
            "RarmU7oVoMRooKt2dz7Xa4mxQCnzoBaEO+4JIUStVmcp5XErly9bb1kW53K5fJoVECm+33QcPQfAPGzZ0gtnZ+fgupKJ6GUn1/TM" +
            "B1GPa91lPZhquql7imCg53Cg7oAHcx4JL2BW3Gg0UBwqXAjA1HWZ8wGg9QIAATDyeWQqlYq2ePHi5UITZ0xNTUPThGBOLuccbFNK" +
            "iQuGLledOsFDg/r9BE1fKCgOpNLCg0aDSR9DJOr1BgA6o1AoLK9UbC2fR8bPElI3AAgAhmGM5ADgpLXHnmjbzkStVmcRi/zx2yXa" +
            "UWpiLv3vRItAXcHQDRQDWYMejx1wgazHK4iIHMdhqeTE4sWTJwKAlJmcDwDREwC6LjMAtEWTE6fUqjUoJdXA5p9+dyDo0HJKeE3K" +
            "Y2mgIOoDFPTb4kVzz6cVs3JsB/lc9hQAmmFwphcACICez8NoNtkAUDAymePLlTKIBPWRn0o4T/6dgKCr4JOE2aege74WfVqDBeQA" +
            "B1oO+F9n2RY0wvEACsxs5PMw/NUApQFAUypr1mo1MTY2NgFWK6rVGoQgYu5gWR6cLBYl3HqBgHpoXgoIqKfA29YHlPy7m9ZSnzEB" +
            "HaR8AKdkiDw34EIBK/L5/ESt5gilwkAwHQCmyQYArFy5fLGU7phl2aAD8v88eEY4AQyUYg2orfzcy8xSAhpSBd2tYjgAOAYpIdBB" +
            "Sh8QEUkpoZQaGy4UFnurg4zRDQACgM7sVfjGR0eWSKk0KSVTfwSu/kEwSAWNumgOJUT81P/9JMBQr98DCKqrxaCXP2PkcdZZM3OZ" +
            "JQBgmqz7LkCkWQCh60oHQIVCbpHruFBKqfjR8kGMXxfmKnot6zqETb1BQCnBYF+g6GpBUkCxABPAfQR/HAeAUkpB17RFAEgp1iPN" +
            "N8kAAEwBQJgZc9RxU8rJnPTF3B8kiBODRe/WNRToYBt1e4woJUtIXQSclByi9JXCIL8D+nq6FUi4qNSPgnHXVyilIDQajco2CQAE" +
            "QOTzEMwsAJChGUPSdVOwlyZuHsA2sE945L7iw6TPTqojUVLRMaVIRAOAgFIyh71/c3d+wsv8w0qBQEMAiJlFPo8YCEQb+ZKYbQJA" +
            "QqO8K2WXw+QDJqFTv6uCHvxCou5EEYpWIQ8UBOieP+jLGvTrGga83kkuVykGEeWDKxm00aXWAhwnbNXJSykjPU/cZ6jHB+bj+zD9" +
            "lLZK6EI5SHIDLcFSJ+CS3EBSsmgB1iG+XsNBYxZ1Pk5Bw0l+0HIwCaKMlLJHwMED56kXljXkdENBXbgmFC81E9IF3Lmcox6g6R8o" +
            "A1sD8EFbLShWACjjfZLTFwAYgCBQRkoFINK0n2gF0orW3DVuXVCOvEuiiNJWClH3QfGlWZrwKXUVQD2DxEGtQi9FoFRrwSliiGcD" +
            "vd5llQEgHKdTHGkWQIDIUEp6aEzTbu40+4PnCHqZew7NfrxKyIlmm9L6EtoETdRd+F1/9xk7oFdxKfzNeLnaEZgBAhlpsk540PEP" +
            "iY2ggbeza2XQQR2cnuRJE3wv05+WHUwTfJsWJwqV4nFG9Jb0+vDz0oLKHm5iUGuwkJjAjwGMvmMA30wQMenMwWyH7qafO3u4ei7/" +
            "uvMHuHcKuX2FQJ1giGk6Uu4n+PYkF5AEAuqWW+gi4X7yC4OSStJLNAxm1kNBopP7lwIMpSnm1tuI/TZF3wqQH6wwdfgmjtMzkMgk" +
            "JE5LYreuLMf9X0dbdULipCNnya0LzsHXtt3vCMGY/SEP/mu5BY7gLRwWXbzGUyJvAATYmzjC5Hsp/1yYvQklC2qYpcGpQRx1AQzN" +
            "o/MBfQHA6/ODxqotyk+8YhzGrZTweM9DZg4vkuO6sJpN2LYNqVQ8IPNdjxAChqEjm8nANE2QoM4gieOaxlHMpQAhEBi3CzqkqnHr" +
            "tcGjgqAkYNsWmk0Ltu1AKRVfgvk3TdNgGAYymQx0XQ9nAoTgDo8hAm86GC0DDNVWAOoFANY0jZghPBfQ5v/JtwNR5fdUICZ39rMO" +
            "yRERQylPO1wpUa1W4dgOisUhrFixEocffjgOPXQ5JiYmUMjnQUKgaTUxPz+PfXv3YufOHdj54k7Mzs6AwSgWCshkM6BgTAhRx/Sl" +
            "4HgREThA3gVPEDq1Yd5b1PjCIQHLaqJaqQIgTE5O4thjT8ARhx+OZcsOxejoKLLZLJRSqFarmJqaxs4Xd+L5557Dzp07MTU3DcMw" +
            "UCwUoGkalGqzaW2Cj/1JCynJs2Bmik5h6+UCiAnCX8khYvw7tDt6r930J+W1/cwUXFeiVJqHaWZw6imn4rWvPRevfMUrcdiKwzBU" +
            "HIKmad4QlWDsin8cSio0Gg28tP8lbN6yGRs3bsDPf/4wpqamUCwWkMtlvfSnoPh4GWqb49N2P8Bwx+9g+etbqka9gUq1isWLl+D1" +
            "512Ac845FyeeeCKWLFmCXDYHIURrHkHEbbmui3KljBdeeAGPPPJz/OQnP8GvHv0VrKaF4ZFhHwjqIKeHw3lKolesSQCyuRzGGg1M" +
            "FAqFRZdc9Ia/27p9+/JGvcFCE9ROxU5uw05qz4pEo/5FnC+VoAkN559/Pq64/AqcdPJJyGVzsCzLM/9S+gmM4OIjZk5BgK7rME0T" +
            "rBg7d+3Evffeg7vuugP79u3B6OgodEPzadKUMFEkafhT22P+dyrlgc9xJeZm57Ds0OX4L390OS56y8VYuXIlAMCyLLiOA8UcNzvc" +
            "ioqICJrQYJomzIyJRqOBRx/9Nb71rW/ihz/6EVxXYmR4CLHRSR3zi9pnGrQfd0f0z5rQKJvN7tq9Z887lRJTuu7MNBqYgzdVhNMt" +
            "AFgwo82scyQQC8yj/2jU9CM62wKhX3Rdidm5Obzqla/En//5h3HG6adDKYl6vQHLsiBIeBdK0yAgwhOOCt+bFqbgOA6sZhNSKSya" +
            "nMR73/NeXHjhm/Cd73wLd971PQiLUCwWvGqYaNn4qFUg6jTzLa1vWatKpQqpGFde+S68593vxfLly1FvNFAul0EECKGBhPDNKSVW" +
            "zwPBNZtN1Ot1kCCc/qpX4dVnnIGHHnoIn7v1Vjz08EMYHR2DJkQrEKXUJE/PcDCUFbMAdEpqEdSifEDDQM51kc/nzeLRq1ZdOjMz" +
            "M+S4LkRksRu904/me8InNBoNNJpNfPCDH8TNn/40Vq5YgUq1AteV4cg0Ev5INYp/FiesbQOoEQGulKjV68jncjj7rLNx7LHH4Ykn" +
            "nsD+/fuRzWY9KAYuIWVZGDsf9o6biDAzM4tlhy7HFz7/RbzzHVdC0zXUajXAD+y88W4UuXkXPvxH8XFxwbkKIti2jWaziSOPOhKX" +
            "XnIJDNPExo0boZhh6DpUJEBeaD6AiEjX9WqlWr+TmWtCqIbroum3jqelgvXYcos71vycMIipc0RKoPnVahW6YeArX/4y/uLDV0G6" +
            "EtVaDYauty4g4sKnEMHBM+k+zpuaIeC4DmbnZnHaaa/Al27/Mk4++VTMzMxCMaCk9E1xSk2AWjV7jwNDmJqaxumnvxrf/Oa3sH79" +
            "OszOzUBKCd3QIYRoJYEiQgbFgYaI8FupZAotnW7oqFVrcF0XH/voR/H1r30NmUwGtXodRALc5hLoQHrH0H8q2Jt0GOFvdPqezhV5" +
            "FBxSSTADlUoNhUIRX//a13HBBRdgZnYGRARd00MNjmfcKAax1r9WHNDy0YGLUFCswmViqTyP4lARN998C9avPxPzc/NQClBSBbnR" +
            "jnRwsNBT0hf+/imcd97r8dWvfhWjo6Mol0vQdb2lkW2ZwJ5iIUSEHxRcPWBouqcE09PTeNOFF+Jb3/wmhoeHUa/Vw2lhg3Et2pSk" +
            "S2wpUrhkFI4ypHY/lpD95/hSUSlPUPVGA4Zh4K+++lW84rTTMDc7B8MwWprQpiqh0ANf79+U8qeHsord927R+EBBsQSRQKPRgFIK" +
            "H7n6GhxxxFGoVqtQijvyCwEQGH7AB8LU/mmcd/7r8dnPfhbMDMtqQtO1eA0iMpaydQz+MamkG3e4rij4iAiGaWB2dhavetUr8Y2v" +
            "fx2ZbAZNy4olngZNE0ek1U8qOOcngqJkHe7ZpB6FhGKGUhKuK9GoN3DLzTfjjDPOwPz8PAzTCDWA2qo37UJnjmg2ByBogUEq2QEG" +
            "Fb7O4zE0mnXkcllcetllaDZtuP44WiWlH2T504b99wHA1NQ0Xnfeebj55pshlQvHdSCEiK0eQvsUCDv8bv/GnTfvtcH96FDLljIQ" +
            "CIZhYG52DuvWrcPnb70VzablnyMP3CPUahIZ0AK0jHtkkGLiSLbouNXohfSCp3e96124+OKLMTs762l+Qn2UmX0hq1DgSim4rgPH" +
            "ceA6/m//b5/q7Guzd19KCaki72cfBACqtSpWH3M0RkfH0Kg34ToSUnrHGY1VmAlTUzN47bnn4pM33QippC98gpcQU+F1CI5Z+fOM" +
            "lW99pHTh+McbvbmuGx6fBwIVcWdtnc4EmKaJmdkZXHbppXj/+96Hmdk5H4RqgYnB9HfpvRim8ayYt06Kp1JbS8MAqeVKBSeccAL+" +
            "7IMfRLlchh6Yz2jrdms8angxlFKQrhdkFXJFCBKhkL3Pl2g0m2g06q3HOBgs3QKPUv7gaeWCFUPXdeRyOZTKJRiGAaksZCkTTk5h" +
            "JkxPz+A1rzkH113/CUjpwmXAMAwvHxFYLF/wcR/gg56BbDaLTCbTqid4Q5wgpUSz0YTjOP4KQMTyzmE8wq2Umq7pKJVLuOrDf44H" +
            "H3wQW7dtRbFQCGOYfvhY/YBFT3uYw7HrrQONpnejucEAyYFmOraDD33oQxgaHkKlXPGCJ1A8rx+YQh8AruN66dGRIvbu3YvHHn8M" +
            "Tz/zNPbvfwmu62J4eBiHrzwca9aswRFHHAGpvBQyEJjZlktQyhO+KyWYFebm51Cv12EaJg499DA0GjXse2kPhoeLAIDp6VmcedbZ" +
            "uOZjV8OVDiABwzChlPRMMwOKyXf/1KoOMCCVQrHgfc62bdvx2GOP4bnnn0Npfh6apmPJkiU4/rjjceqpp2Lp0qWo1+pwHMerB0SE" +
            "1hFcCoLreOf9F1ddhXe95z1+MAiI/tYCkYQX0+AWIFKVZWJf4ymeAIpUuwKNLJVKWLduHV537rmolCvQNK2T38Lx5I7ruigWi9j3" +
            "0j7cdvtt+MGPfoA9u3fDcRy/2OMdjCCBkdERnHbaK3DF5VfglFNPQaVShvSXeJ7gfT+vJGzbglQST295GvV6HYetWIHDDz8Cxx93" +
            "Ah56ZAO2bHkCRIRzXvtafOBDfwrHdQC4ME0TUkl/BUdtDF8vYGPFIBIYGirikYcfwTf+1zfw8MOPYH5+3gsmCWEsY+gGli9fjove" +
            "chHe/e5345Alh6BSqURAIMKiWHTBq+k6ypUyzn/9eTjrrDOxYcMGjIyMpKTmew4VGwwAnLDEi7mANppY4A+llLji8sthGAaazWYH" +
            "c6M9s+e6LoaGh3Dffffhhk/egN/85jcoFgsoDhW9tXZbOtl1XTzwwP342cYNuPyKK/Dud78bzIym1QAADwDKhW3bqDfqqFar2PDg" +
            "BixZcghWH30Mjl61GmtOOBFvuvAteOeV78Bzzz+Pc849F9mciWq5hmwuCyldEABJBPJjCcUMQa25vZpmQNMEPvOZz+Ab3/gGbNtG" +
            "oVjE2NhYWEsIYxzJeGn/S7jt9ttx191343/ccgvOP+98lIKlJVSYgowuK4MilmEYePvb/hj//u8PetaWe4z3GqBWJHoN8U3OPUeH" +
            "L7dcQK1Ww6pVq7B+/XrU6jUvuxdJ44TFHd/0B6b9u9/9Ht7zvvfipZf2YdHiRcjmst7GCgIQGkHTCJoGaIJgGDrGxkaRzWXxv//3" +
            "/8KnPv0pOK6NYrEI8gO2YJVQrVTxg7t/gHKpgrVr1uKY1cdg7doTccwxq3HLLbeiXm9gfHQMH73qU3j8108gX8yGVkMqCSX9DS2k" +
            "C+nfHNfx6/6Mj3zkI/jKV76CXC6LsfExGLoGEt7qIvzt389mM1i0eBL79u3FlX9yJf7pn/8ZI8MjcB3XUyLFscAwFJCmoVar46yz" +
            "zsTq1atRr9fRuS7sNT5GYeEuIChmRF1A21YZQURdrzdw5plnYXx8HPOleRi60UFQC/5J10WhUMCGjRtwzUevRsY0/ABKwdA1CM1P" +
            "m4p4CtgTrgIgMDk5gQfuvx97du/GH/7RH2L1MathGDrm5ufw9NPPYOODG1AuVbBmzVqsXn0sTjhhDdauWYO/uOo6zJefw7/dfz2I" +
            "CFf819vw3//bDfjq127GmhNPQKNugTLeeWvMEIqhCQ2SJQzDADPj6muuxg9/+EMsWbIYiqVnHQwvxRslSIVLQ8WQUqFQyMOybFz1" +
            "katwyJIlnrLUatAiMUE0UCafJzE+MY5zXvMa/N9btqBQKPgNH31N3+5qAfRu/ENOrO9TrGgSIFdKBU3T8OpXnwEpZWeGjEPjAVYM" +
            "oWkolUq48aYboVghm82A/CqfpgtomvCtAMUBwApSeqsFx1UYGRnGc889h1tuvhkTkxMoFApoNOqo1xo4ZMkhWLNmLY5ZfSzWrFmL" +
            "tWvW4KqrrkOp/BzuvvMa1M0NAIC77rwaF//Brfjg+67HV79+M9aceDwatSZMMwMWDE14rs00TChmfPyjH8U999yLyUWTYFbQdQ2a" +
            "aG0LQ6FlhJ/I8jKMRATpSmQyGVi2jU/ccD3u+N4dyGYyYKUAkcwHIyIoqbBu3Tp8/W//1s9WJlNzerTZDp4H6HAB4M7dOZhh2zbG" +
            "x8axevVq2LbtLXXaY4rA70sXxUIR//zdf8HmLVswMjzslXgNDYZ/03XvpmnCA4QuoBsifN4wdZiGBiJGPp9DoVhApVzB3j170WhY" +
            "WLFiBU5Ysxarjz7G1/wTcNVV12O+tBV33/WnKOv3Y2f1eeysPo+y9gDuuvNPse7Vh+OD770eTz2xGdlcBk2rCdd1YdtWWCO47mPX" +
            "4d57fozJiQkACrouYOgCenjMkb2ABHnH75+DrgtougaGwvDwEJ7avBn/+E//iEKhAFe6ccpkJNASRLAsC8cesxoTExOw/e4dPggs" +
            "bNEPkTeWAm4TvF8uh2VZWLpsKRZNTnrRNCVsA+O/RxMaypUK7r77buRyWU/zNV/gvtCFSBx+BCFECI4AMEILypk6zIyJFStW4Kij" +
            "jsaqVUdjTSj8GzBf2oTv3/UuzNKD2FF5HsQEYoEd1ecxJzbgrjv/BOtevRwffN8NeOrJzcjlMmg0Gp7LUhI3XP9J/OTHP8HE5Dg4" +
            "EL4hQouladTZuUQACUAI73lNJ+iaRxrJZTO48847UalUoAkttjRuP2/HdTC5aBGWLVsG27IjNKV+koKMhYyKTan2cTz170eljuPg" +
            "kEMOQTaX9Zkt1Gb+Ocy6mZkMnn32WTz77HbkczkQIWb242SNqO9gfwgSoGnexQ9AoOnee13HQbVSwXHHHo+TTzoFxx13HK666pMo" +
            "lR7H9++6Ai/hYbxQ3gHBBEc6cKQNwQIvlHdgP/0cd911Oda9ein+7P034onHNqE4VIDjOrj5xltw37/eh4mJ8VDzPQvlAZZE75kI" +
            "AYCF5l2dXD6H7c9ux/bt25HJZFp8Qu505Uop5HI5LF261AtEE03+4M153V0Ac3oVMLqWhxcDjI+NQde0CIo5sVXJ0HU8//xzqNfr" +
            "YWlV+P4zamXap9JEP02IAASeNTB8y2FmTLy4ayc2bPx3rFyxAtdf/xmUSr/CXXf9AXapR7FjflcofNe/eSAg7Jjfhd3q17jrrovx" +
            "6jMmcc2HP4NfP/o4bv/LL+P++x7A+MSYr/mBm/K1XkRZT21mnOMpVRHwBgRB13XUajU89/xz0HXdD6Y5ZnFDY6wYuqZhYnw8BpS2" +
            "bUgGnimg90PhZ5+ISNSqD0X5cl7BwUNoGDGGxEuOxQDB58zMzIZsHRLkXRj/IlI7WzeyRVycs+f52DBcJobjSBQKBTz2+C/xtre/" +
            "A45VwX0/uwAvyCewd24OpqbDkXZaOxR2zu6FM9bEd757Ltafdheu/u/XozCkY3RsBAB7vt736UJQa0XG6TmUdgEFYBf+CmpmZsa/" +
            "ttyxnyq30ZxzuVwEU5zKlEAfzycAoNHGKWsjUAY0JVAHd65zq7fksJTb6K4UKY3G25laRQiO8e87iZtCEzAiBCcihlIann/+eSya" +
            "GEKDKmiqprdy6KER0lVoqibqXEEmk8WRR05i/8zO0MfrUVcVzfgkirxLbyTFKejJShySHtBRjOxro63e/qBHDJDk89sYQZGTbDTq" +
            "fsWKu459UEphYmLc477FN3dtET7avjdadexofAiCQ03AzBio16tYt34dbr3tU5idU7jysg0YNcYwNGyiaVmh6W+/WZaFoWETY8Y4" +
            "rnzrgzjppNfg29/+O7zi1FfCdpowTN0TvkZhPwL3MQqHEzhV0UTPxPgEWpN4oqa3kwoXSwRFvEsiC4gXHAN4VbTopwc75MZWAtzi" +
            "y5MQmJmZhevKsHLWGdEyBBEcx8ERRxyBfKEAKWUL6FEht8caUXC0duv1GS8B0YMwOz2HM886Cx/4sw/glNNOwudu+ygefaSJd1z8" +
            "MPKZPPJFHZZlJwjfRr6oo5Ap4O0XP4TFI+fgppuuxo4dO7F+3dlYtnQ5rKYdJnVi14cjDKV0iURUxrc2UqJYKODII4/06h5EHd1z" +
            "HKG9ua6LmZlZr0TdI/fXrxEQvWoBnDCOvGUVwmoTdF3H3r170Wg0vJRsbG/deNXLsiwcddQqrDpqFRqNRtvmzC3rEmVZMyf/Vorh" +
            "uhKsgP37Z7D+rLPwkWuuhq7rqJZrWHvSWtz+Nx/HEw+7eP/FT0DXDGRygG07YZrXth1k8gRNN/G+ix/DsuHX4XNfuA5btjyDxx//" +
            "NTZv2YxsNg9AwHEkXMdLRilOL8lyRDliSs1ByOIRZVetOhqrVq1C02dFd5Bfg9S/INQbDezduxe6rqe3mDEOVh6AY6Y+2Q20DtQ0" +
            "DOzZswdTU1PQNT2W80cbnUlKiaFiEW9+05vRaDQ9QUoFpaJf3YqGOzTe/+0J3yNz7N8/jbPPPgcf+/h1fnMGIZvLotloYs3aE3Db" +
            "31yLp38JfPitWyElQRgStu3Ath0IQ0FKwocvewYrx9+Iz33h49i0aTOe2rwJ27Zvw/bt2/DCCztQq9XRbNqQkiEl/P6FSMosaZPL" +
            "DoeJkHTabDRx0UUXYahYRPswjujrWSnomo6pqSns3rMbhmHGAcAJ2s8HWAxSMbPMMQYu0Gay4VWspmdm8MzWrTBNM1yqJF0UoWmo" +
            "Vqu47NLLcNyxx6FUroSxQXQ38KhJ5bbHvNy6DIV/zjmvw/U3fDIUvmEY0DUdGTODRsPCmhPX4C//+qPY9riBj799J2xLQugOhO7A" +
            "sSU+/sc7cNSSN+Mzn78Wm57ags2bN2Hrtmfw1FObsPPFnchkMliyZClyuQJK82VUqzWwIkhXtdxBZCmYpv2sFIgEyuUKjj/+BPzh" +
            "ZW9FtVr1VzNIyJ2wnzsx8cwzWzE9PQPDMJJrvTx4XlBP1f82YYeNlmH/Xdt8OSHgOA4eeuhhvPGNbwi5bxShJFJQUSdAui6GR4Zx" +
            "3cc/gfe+/z1oNi3k8hm/piBaPQFtvZ/cGoYMQGD/S/tx7utejxtvvMljAPn1d8XSK+f6qblGrYkT1pyAz//V1bjmg5/Hze+dwp/f" +
            "Ngow4/arZnHsYZfils9cE2r+1q2e8IeGh/DGN78Rxx13LEZHR+E6LrZt247vffdf8Nxzz2JsdAQyJN1REqkuNrAJELAsC0SEG67/" +
            "JIaHR1Cv1yKk087UuWKP7fyzhx6C40ifpta+VExO3lFqhSi9MSSXy2WGVqxYfunszGzBK+xEWkLapm9xpErHilEqlXDRRW+BaRgd" +
            "y7329GazaeHoVauwbNmhuPcn90JK6RVGOnpb2mMQr7dw3779uOCCC/Gpmz4dUtFbfQZtxyoEms0mlh26FGtOPgp3//2j2PD9Bh7+" +
            "ocAr1lyMG266Cpu3PO1r/lZs2vQkjlx1JP7oij/C0UevwtDQEEwzg0KhiGNWH4NzzjkXe/bswVNPPYVsNutz9ji2PA7MluJwi3hU" +
            "qzXYloPPfeZWXPD6N6BSLXvEkEhjSWuZ7Z2vEAKVagWf/dytqFYrMHTDTzlHCCQpMQF5WwvWGg37e8xc7acxBGizXujiBsIGDvZS" +
            "m9u2bcfGjT9DPp/3KFlIzm8DXv6/XCnjkj+4BH/1lb/GxPgk9r20H/V6E0oF5+SrBXsXxbZdTM/MoVKp493veh8+/elbQu3SdQNC" +
            "aNCEBk3ToQkdQmjejTSYRga1agMnn3ISbvzch1Gas1DITuIvrvlv2LZ1OzZtehJbt3rCHx4Zxpvf8iYUCnm/CUSEbW6VShWGbuDj" +
            "H/sE/vht70St1sDs7DwcWwZ7eoLCfkyPUdxoNPHSS1OYnFyMv/nr/4lLLrnU6zXQ9M7xR5GYx5US+XweGzZsxNat271EUMcQSU7J" +
            "AXDfW8d2WoDlyy6dnZsveKPiiFLn74VA9/L/TavpWYGLL4IbkCe67PYpfA7/6tWrccEFb4Cum9i9ezemp6dQrdZQrzdQr9dRq3n3" +
            "TSODM05fh49d+wm89bK3wrKssP8+pJz7Zp+5fdnlpaFt28H/8+2/x759u1GpzmLz5s3I5nJ45pmnsf3ZbdizZzcuvuRirDr6aJiG" +
            "gYyZ8UHlgcuLwr1M5fr1Z+KkE09BpVLF3n17MT83j1qtjnqjiXqtgVqtBtt2sHjRElx++RX49Kduxto1a1GplKHrRrydjDopc8pf" +
            "Yt94403YuWMnsrlspBtJdEkBt1rDqIsF0FPSALGDaAmaOhosW6PZCFJJDA8NYcOGjfjpT3+KN77xDSiXyh6JIhyEQPE5Dj4HoFqt" +
            "YnRkFNd85Bq84+3vwJNPPoGtW5/B1PQUXOliZHgYhx9+BNauPRFHHXUUAKBSqfrEEd1Pe/r/kwIUg0mAiaGRgGTy6vlK4XP/4wu4" +
            "/6cPYGx8FMyMRx55GLt370axWMSLL76IXC6HY489BqZpQhB5VsUXPvkNrII8V1OtVnHKyafg1FNOwwsvvIAtWzZjx44dqFTK0HQd" +
            "iycX45hjjsVJJ52EpYcsRaPRQKUaEGUjFjRB+I7PmPrRj36EBzf8DEPDRT99LkDRNGlq4W6BhBDXy71zZxAYTQRRW3dNq/dNaAJf" +
            "vO12rF+3rtX37vfNx8etUVhr0HUdUkqUyiUMDw3jvNedj9eff4FHw2b4dC+GbVth7iAkVQYpVfLCTKXYM8M+JYuZYOgek+fGmz6F" +
            "++/7N4xPjAXbq6BQLGDfS/ugz+iwLRtj42Nei7nmsZm1wI34ABBEEBQUsDQ0Gk0IIXDE4UfguGOP81cinnUTmgZmBatpoVQqef2A" +
            "mh7rFQyJW9yaRaCUR7Apl0r4yy/e3hJ6wrApTpi60i8vtEsMwG0ZqfaiR9y3e1rh6WCxWMQTTzyJ27/0ZQwPD8NxnEhrdxvvLQhk" +
            "CH6tXw8na5RKJVTKFVQqZZRKJZTLZdi23daVK8KbCCtUraZSVt6qQNd03HTjp3HfT+/D+NgomFVI1giYSEE7eK1ag2u7MDTDr1SK" +
            "sHXd+1vz2T8eCALrYDs2ypUyyqUSKpUKypUySqV5vy1NQdN1TxGik8pSmNKO62J4aAi33f4lPPHEUygW861eA6IuFCAeKCckuk2W" +
            "iZUmOSHLFUkHByVOIQRYKYyNjeJrX/86vnfHnRgfH4dj2x19/vFRai2rIITHnNF13SeJ6P59PdTCAHAi0lkcCxpBscDwhk98Ev96" +
            "779ibHzMF74WFnaC4g4B0HUDU1PT2Lp1GwqFgr8jp/+dEF54R8K3CAHwvNZ2TXjarelGeLy6bkDT9BZdjOJmv2P+QciuGsP37rgD" +
            "//Nrf4ux0SHfirZbjXbTz52gWGgxKNqKxtElWDRD2FYBDIQSlHdN08RHr70WDz/8CEZHR2H7IAj7/UJrEG+bjt5PvMEPgCjqO+N1" +
            "FCWVd/GFhus+9gncc++PMT4xDlYqrOx52ktxEBCgaRr+8R//CfV6A9lszuMwBhYmaAFHYAGEf74iPD7RPi+AWv0FHf4+6Bf0raNl" +
            "2xgdHcXDDz+Cq6+5FqZpRM47HnkzOllXyW6BB3MBRJLTRvpxR3av5QoCoQU+MGOaaNQbeO/7349f/PKXGBsfg23bYfdwq7tXtQ1F" +
            "iiA9EQSRwU8x7fGOzXVdZEwTYOCaq6/FPffc41XcImbfM/0tsx7w9wAgn8th69Zt+OxnPguCQDabC+MYzxJEgAjEji2wBkn/otFz" +
            "0E8YbYsLNP8Xv/wl3v3e96PRaHhjcPxYhURkTF+XwZ2ptah+AeDtE8EtEje3yBwdqeC2GnWg/ULzEiO5fA7z8/N455V/gnvuuTfU" +
            "Qtd1WzFBW8MkpxWUI4JugShON3McB8NDI5ibL+EDH/hT3HvvvRgfHwez9Iiamj+NJDINUgjveANgMBjDQ0N44IF/w7XXXotKpYKR" +
            "4RFIqWKroK67PXZwHLjVRRwRvmKG63rzhSbGx/Gje+7BO975JyjNz3trfqVaFgXUg7PXLvzIlC+4fecB8qZpFg9bvuyS+VJpSLoS" +
            "lDAFgRKmPVP7AAQ/QWOaBppNC3fffTdcKXH66acjl8uh0Wz6Q5+oRRptHyjKbecR808BGDxA6YaO4eFhbNy4ER/60Ifw5JObvIAP" +
            "ymPlappv+kXqfH5Gq8qYy2bx3HPPY+PGjTjyiCOwevUxUFLCldIXSsvsA53+uSMEbwugpFJQUqJYKIKZcdvtX8J1n7jBy4jmMlCK" +
            "Q2p8kIhKHNDBXUZFEpEQotpsNu9gpo4RMZ0AIORNzSysWL70kvlSaciVsrXgo343Oohv46p8PpvQBO6//3784he/wIoVK7DqqKOg" +
            "67o/GFJGhmJyrIoWswgRdnHQA2gYBoaGhrB//xRuu+2LuOWWW1AulTE8POQFfLpHFmlpf7tAkjTa4xhkM1nMzc7i3h//GPNz8zj2" +
            "2GOxeNHisE0NEReQNPOVI4CNNbYwI5/PI5vL4pGHf46r/uJq/P0//AsKhbw/SDIqfIoN50oSfpJVCDsZhVapVpt3EHUCoGNMnOsa" +
            "E6YQi9addfrf7dixc7llWUwRaFOXCRXtYGgNbPDq58GYuHK5DMM0ceEb34A/ftvbcOoppyCby8G2LNiOHZJE0ggVgrxpoWYmAwDY" +
            "sWMH7v7+3fiHf/gH7HxxJ0ZGRvzMIEco2z6TJ0bjSiK7ehnD8OZ6XU9SKpTLZRx66HK89bLLcOGFb8KKw1aACLBt2+MkcDDZXLSG" +
            "YKAVx2iahoxpIpPx6Oa/fuxxfPs738GPfnQPHMfG0NCwP5wKYTDdr/A5QfhgMBGRpuu7pqfn3ilE55i4RAAIISbPOvOVf7dzx67D" +
            "LMtSJEh03wWrcxoyRSpa0ckeHmXc6/svl8vI5rJ4xamn4fzzz8PprzodK1euwNDQkJ/kaUW30S7kYFDkk5s24YEHHsCGDQ9i7759" +
            "yOfzyGWzYPbIph5xU3Q1+5xgP6OtXMGNFQMkwjFvS5Yswfp16/Ga17wGa05Y4w2KzOWgBev8IJj1AzdXSlQrFezYsRM//8XP8a8/" +
            "/Sl+9atH0WzaGB72GmGVUq0gMpIiXqDwAUARkdA0/cXpmbl3CiGm+wSAmjhr/br/s/PFF1c2GpYSPgC6aX+iO6CIyVbxMS/s57il" +
            "lKjVvClZI8PDOGzFChx55BFYcdgKTE5OhsUYy2pibn4ee/bswW9+8xu88MIL2D81BaUUCvk8MpkMGF6/nNeZQ+FvElETzV1qJRxj" +
            "HIWTSGRgxUKGKizLRqNWB2kCkxOTOPzww3H4ypVYunQpxsbGkMl4QKzV6piensaLL76I55//DXbs3IlyuQpdJxQKBQihhVofXUZG" +
            "N7peoPAjANB2TM/MXymEmOlnUCRJSazYH42RUlVOAkNbgi/y2oA7703GIEI4U4eIMDQ05GuJi+3bt2PLls0hoSQ295e9eX+GrsM0" +
            "MxgeGvLImcxgqHD1EfhOIUSstTyNQZP2uLdEBMCilR6TXuRuGjrMsVGwUqhUKnj00UfxyCM/j49NjuRJSACGbiCTMTE+PhIbLCWi" +
            "Gt8W7R+A8GNjgvw5wdRfLcB1GWBJ0bOg7k2o1Nat2D7VKgCBYPJy9kr5efrWTQgN+XwO3iZXbQUnipJS4jThVm9BS/jhmhkAq/6a" +
            "JTgxpPaPG6K1v2HIf/A+2DANmKYRGYDRsiZxMLTW/DFNjwqekD6Ob0Dhc2s1KtPyAGmMIAUFGenx6Ny2hpI6iVLcAUdYQQEzSBPe" +
            "pG6Or+dblDBObVWLJYVEJPMm0MrWcUJVLO0qMCfS7Tk+cRMQ/oZ7DBAEmKL5CG4jzLaodUHuIBogxncbiU+y5qTjWoDwEQ70YOm6" +
            "UIbRHwDIUxp2qduG54zUffqQMteOErJ9QddRlEAa+90WbEYvXstvxreC6bXFHaf0z3MaICJXOFjzC9EqlTNTPCnVg4tBaevnHsJP" +
            "2pmlq/BbMz9deGOversAw/C3jWF2Yjz1LgFg0kFQt4RIbCoa+XEBhXyDtC1qWqNZ2zSIevVCpDRNcgosONmycdsmBEF2H8QgprCu" +
            "EaVz9R6+8TIL3/vbGcAFGAAcxcwOyJuOR+170/exuVHHucdL34mAiGl6jyUGJX7XINO0uzBpUsxrR629jawaKgwl7JjSJmBOuhac" +
            "DEROkHY/wo/sSOIAyXNi0lyAYsASJBJhzL12hqfeO1unuQZOA1YsDuUFD0zkNnZx2jIwDRAJO3Qngj7tfrvwD4a/TywFB8bfA6Xl" +
            "A4D6p4UrZXlLLHQ0dvQ7U6BnyjilYTTN2nDKawZtkYm3nXerpKUIpU9A9KX1L4fJb984CmwNugpgqbguSHRWhDllk8NewODeuyES" +
            "esw3op7j0AeemcZ9ahMnSI+7bKOb+FxfweZBFH7r8+qDAgCKVT3g8QWt2f2NpO/TJSTnYbqAqnu3a+dOXxhwkCJ3cVkpkX1X4XZ/" +
            "LtW6JD0/gPA5wVyyUnUMOiBCuqqqCTrg/cu4HwWllE0ReHC95oHGJnF3bKXmB7q8l5PrC9wxf3FhWt/F36evxhjVgcfEOY5d0jUN" +
            "YBCrA9kNnAe1yr3f0e/nDzIyhbs8324NGF1MNw8k+AOJ8nsrmj+jhVWpr30DiUKXL6ymPWMOFYCkzeYG3rKkP2EmuXjqgpDBtlDq" +
            "BTTu7m1SrMEBC77/fP4Awg+TVgQArlIzPvuLqW20gB6lRtTr4ELBUQBErVGfHh4uSiFIOwjbVw4gH8YBtLv3HwEkaVzquNxu4Osm" +
            "+P7cQe8hn/2b/I7t4wGplJr2AaDq9TjbU7S9UzkOSQBidnZ2Wggx5w8jYHShanW99bWRdO83pH8FJ+wt1NleHp/mwXHWUTv1LDaV" +
            "pK29O6qNbWNauI2+xrEZLm1C486BEqkmfwHC5yBzwpizbXda13VBRNLPB3CSC2D/SanrWapWGyUG78qY5qRt2UyimytYyPrv4O58" +
            "0ddWyj09Fnd3E2lWg7sTTLrmFwY0+Yz+BkWxAmu6IAZ22bZd8veD7gCAiFUAAUlEUtehAFiO7WzLZrNQ3M+e1wObgD7FmPxZieP4" +
            "GBGWMMe0NNbhlNTrwJz4mnb1TrQa0SkgCRrf3lHVaQkSWuC7VEPThB//LmYhCKzUNsDLBPoWQEbTwh0AACyXiBwAXK1WNpkZE0Qk" +
            "egt7ILsdGwwVFVwSzz/p1vn1nceSBJDOB9qbXzo/N+pakgXMHaY6WfDc1dwvIMpP52d4nTNwXHeT/4wDWG43ADAAKQQc13VtAPru" +
            "vdNbhdBmMxmTODoWq1+h9gwPDtRaDOD7O3YjTAFG++emCT1FUwcVPNpjCqDH5yER6O0G0l8BzDab9lZd13UisoWAgzZySDsA3EYD" +
            "DhHZ2WyWq9XqfiXlo4VCAUr6mwLwAmO+BbqHXhai98fFhdntPf0JPVlYaYLqJXjmA9P6RGvCrDSvMedR27b3+4CwGw04QfN3WmeQ" +
            "BDwAEJEFQM3MzT2Qz+VAQojB9bRbfxm6mvj2AVX9fHNUMxNB0uP1XVvhEq42dxU89yn4g6b1MfNPQsB2nAd8c28Rke25AchurWEK" +
            "gCOEZbmu29A0Td+5c8/jINpeLBRIhVOKe+0yFfcBXWKywYCTahnSNTNZ4N1f3+EakmILTg7Iugk+Let3MLQ+cl2UEIKgeHut1nhc" +
            "0zSdiBpCWJYPANUTAI0GLCJqGoZhSymrlXL5juGR4QSaRqdkk3z/gqP9rpahN1gYSTFBl1UFJ/vv7toenerVIx4eWOvRt9ZHX6/r" +
            "Ghzp3iGlrPrWvNlooC8ABANCLCFsS0pZ1zTNePb5nQ+AaOvQcFEor8WnMwlyIO6hi6UYxEIkBoFdTGiy0NsCt3TMdExB7y54LEDw" +
            "3JfWR0kcuq4JZt5aqdQf0DTNIKK6ELblLwXdtObQDjfiutB1Xdd0Xc84jsOapu2dGB87r16vB5MuaUHr+oHy+IPV8ftI8/RFIulH" +
            "07hHeZp7ZXq6fs+gWu9zmbyWOW5a9ueaTetFTdNsIUTJsmQVHiegbwAwADIMqUtJmmEYhbm5+T3jY6PFYrG4plKtqs7cQO9M4IIL" +
            "yrwQ69L/xUtttBygINOrMLMgwfdp8oNxhNmMqUkp/2W+VLlb0zQhhChpmlNxXVThdQKpfgEQzAkQuq7rSimNiHLTM1NPLl68aE0m" +
            "Yy6t1+syEQSMBW1d0rPy1m9eYCAOAfepXb3RdGCCX7DWB40v0jQNjYEn5ufnv+CNtKGKEKJiWbKSpv29AMBem5gUuq4Lr25Aolwp" +
            "P7p48aJX6po+1mg0WiDgAyFrJk+66B8v/LK8fmGCX7jwF2KxmCENQ9eEEDuq1eonlaKqF/WLsm3bFQA13//zQgAQuALBrBEzZyzL" +
            "sWr12i8XL5o8RTf08UajIcEsQAtz6QsS+gLAwoyBkk/9EksPhuAXovX+L2mahiaEeKFSrdzQbDr7hRBum+lvtK/9+3YBAQhcFzAM" +
            "QwCAYVCmXrfrlWrloUWTk0fmcrlDm5bFUkqmXoFhNw5e3/EjL6AQyRicusYDFDgHFfxCtD7SMcWshBAwTVMQ8OtKrfqpZtOZ0jRN" +
            "CiFKbabfQR+jYnuCQEoJwzDIXwBkXNexp6anHxwdGdGLQ8XjCRC246hIHvrABZ/WxXswBT8Aw5i5TwIKH6xVSWegRwDrui50XWep" +
            "1D/PlypfUoprgeZ7wrfKvum3e31DvwBQwRYn3qx6MDPpgNCmpmd/qQmxZXhoeFkul13CzOS6kpmVP9M44BG8vIJnHow38LII/uXR" +
            "emZmJhB0TROGYZAQYnOj2fxiqVT5ofA2Wmz6wi9blhX4/WZaN9AAbP4OsGQBFDKZzLBSaoiZi0KIIdu2XU1DZtmyZWcW8rm3sOLj" +
            "bNv2NmhyXWZmRf5P1+88YMH3fl+/wuyuybwgwfcpfA5HtBG8YbSa5o/e46cd2/1+pVbZ6AV2mk5EFSKqtml+s5vfXygAAhBkfBAU" +
            "fRAUmLmoacjYtrQ0DblFixavHSrkzgaJU1mpSVdKuI4DV8pgOgijbShY2sw1os5OxJdV6H0Gbf2k9Ns1ntMDGfIZnBROCRHhNPBp" +
            "xfxrx7EfrNXqm7ygTsv4BZ6qN/jJqVgWqpGIX2IhBG70v89QBkAum0VRKbOglCoAyAshCoDUbVs6ALhQyI4PDQ2vymXMNUITq5lx" +
            "KDOPM7MWzg72hzuD22YSJrR5c2Lr9W9D4xei9fFx+pQwUq99Ew72BDcLxm5mtc1x5VO2bT3rOM6s92LNAOASUQ1AXQhRE8KuNZth" +
            "tG/1Y/YPFADB+0zfJeQzmUxeKVVg5hwz5wBkNU0zpZQspQwKEEa2YAxljdx41jQnhdDGhUYjICoSkAeQY3AGTBkQG2DWAejM0ADW" +
            "GBCsIHyuu4jw3inxXFRshiUtECzciz1IHG2fJsXenHoFQBEgmViC4fqJGIeZLBBbrLgBRh1AVSlVYlazrpLTruvOOo5TkYCjAULT" +
            "NMPLx8AG0CSihr/Or1mWVfcj/WY/Ad/BBEDw3sAlZHM55KQ08z4IsgAyzJzRNBgeciVJCQVIKWWclhSdralpCATszXvStLa9uKOv" +
            "0wLLcCDnsfALQMSAhL/hVypPRkqpIsF0WmlJANA0TdMCDr+UcHx+huWb/CYRNTTNrjcaaPiCt9BlBMzLCYDogRu+Rchks8gpZWaZ" +
            "OeODwARgsK/R3klCQ8cw1U5VkxI8IC2Yf1uyH/B50rSu72P/XAPSpktEbkDO8YVvCWE3m83Q1NtJ5d3fBQCSgGACyGQyMJlNk5mN" +
            "CAg0/0a9tq79T/QTWAYJj5kdCN8hsm3Lgh0R+kER/MsBgCgQAm03/JuezcJgzmieX2cRMfP0n1z4gTtQRKQ87bdksxny9xz/FsQR" +
            "6rdpyg70s4Wv7QEoon/T7wHQETuoCG3bbfubfxe+7GB+T9rt9z8LJVofhJ//F7iCT4RA2wqzAAAAAElFTkSuQmCC";

        public static Bitmap GetLogoBitmap()
        {
            lock (LogoLock)
            {
                if (_logoBitmap != null) return _logoBitmap;
                byte[] bytes = Convert.FromBase64String(LogoPngBase64);
                using (var ms = new MemoryStream(bytes))
                using (var loaded = new Bitmap(ms))
                {
                    _logoBitmap = new Bitmap(loaded.Width, loaded.Height, PixelFormat.Format32bppPArgb);
                    using (Graphics g = Graphics.FromImage(_logoBitmap))
                    {
                        g.DrawImage(loaded, 0, 0, loaded.Width, loaded.Height);
                    }
                }
                return _logoBitmap;
            }
        }

        public static void DrawLogo(Graphics g, RectangleF bounds, bool darkRim)
        {
            DrawLogo(g, bounds, darkRim, 1.0f);
        }

        public static void DrawLogo(Graphics g, RectangleF bounds, bool darkRim, float opacity)
        {
            if (g == null || bounds.Width < 2f || bounds.Height < 2f) return;
            Bitmap bmp = GetLogoBitmap();
            if (bmp == null) return;

            float alpha = Math.Max(0.05f, Math.Min(1.0f, opacity));
            GraphicsState st = g.Save();
            try
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;

                if (alpha >= 0.995f)
                {
                    g.DrawImage(bmp, bounds);
                }
                else
                {
                    var cm = new ColorMatrix(new float[][]
                    {
                        new float[] { 0.55f, 0.25f, 0.20f, 0f, 0f },
                        new float[] { 0.25f, 0.55f, 0.20f, 0f, 0f },
                        new float[] { 0.20f, 0.25f, 0.55f, 0f, 0f },
                        new float[] { 0f, 0f, 0f, alpha, 0f },
                        new float[] { 0f, 0f, 0f, 0f, 1f }
                    });
                    using (var ia = new ImageAttributes())
                    {
                        ia.SetColorMatrix(cm);
                        var dstPts = new PointF[]
                        {
                            new PointF(bounds.Left, bounds.Top),
                            new PointF(bounds.Right, bounds.Top),
                            new PointF(bounds.Left, bounds.Bottom)
                        };
                        g.DrawImage(bmp, dstPts, new RectangleF(0f, 0f, bmp.Width, bmp.Height), GraphicsUnit.Pixel, ia);
                    }
                }

                // The reconstructed squircle artwork already bakes an optically calibrated
                // continuous-curvature specular bezel rim, so no secondary outer box is drawn.
            }
            finally
            {
                g.Restore(st);
            }
        }

        public static Icon CreateAppIcon()
        {
            try
            {
                using (Stream icoStream = typeof(BrandAsset).Assembly.GetManifestResourceStream("Kora.kora.ico"))
                {
                    if (icoStream != null)
                    {
                        return new Icon(icoStream, System.Windows.Forms.SystemInformation.IconSize);
                    }
                }
            }
            catch (Exception) { }

            try
            {
                string loc = typeof(BrandAsset).Assembly.Location;
                if (!string.IsNullOrEmpty(loc) &&
                    loc.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                    loc.IndexOf("Kora", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    File.Exists(loc))
                {
                    using (Icon assoc = Icon.ExtractAssociatedIcon(loc))
                    {
                        if (assoc != null) return (Icon)assoc.Clone();
                    }
                }
            }
            catch (Exception) { }

            try
            {
                const int size = 48;
                using (var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb))
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.Clear(Color.Transparent);
                        DrawLogo(g, new RectangleF(0f, 0f, size, size), false);
                    }
                    IntPtr hIcon = bmp.GetHicon();
                    try
                    {
                        using (Icon temp = Icon.FromHandle(hIcon))
                        {
                            return (Icon)temp.Clone();
                        }
                    }
                    finally
                    {
                        DestroyIcon(hIcon);
                    }
                }
            }
            catch (Exception)
            {
                return (Icon)SystemIcons.Application.Clone();
            }
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);
    }
}
