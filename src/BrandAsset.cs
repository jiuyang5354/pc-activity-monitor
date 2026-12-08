using System;
using System.Drawing;
using System.Drawing.Drawing2D;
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

        private const string LogoPngBase64 =
            "iVBORw0KGgoAAAANSUhEUgAAAIAAAACACAYAAADDPmHLAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMA" +
            "AA7DAcdvqGQAACKqSURBVHhe7V0JmBXFtSbA7Pt279zZ2GHYmWFHjeISjEvUiC8mfi4IiiYv5ntP2RkQI5qocUlMXBKTaDQxmrjg" +
            "ioA7oGyKosgMCGLyMneGmQEEZue875zq6q6uXm5vd0Cc833/3Nt9u6pP1fnr1F7To8cxlMSkNEAkJacrSBWQBskp+Jt4z4hk+ZrC" +
            "sHBiePE5/l0Oqw9j9n4Wt1k4+g2fT8HfMWy6qgteqzoJYRIRSSkg58sJI5lZeZCbF4b8giIIhYshXIiIKChSgPf4dxuEIwwYlj5N" +
            "nukKhE3uSSiMOEyTGcIRCIUjUBAKQ25eAWAeyvl6XEuoMMIyIFICYcoIESYJjpjcO0YotNLRBQoVAtCnye+OoZJcIzsSQ87v40bI" +
            "2H6YH2dwg/g1TMgifFDxO0Px8UMEVIgnWMyAiHRfTIB8HS/IRrGEQlx+LcdjBzGNvOSLabcC85JaGPl3p5Dt0WUiKmHIUBOIz8qJ" +
            "UH9z6UHsnpffb4UIGkBw2aK+Ztfip5P3yc+r7wqimhAg2yeuIr6YEhIpVlkvM1rOCBn8vpwgLzB7rwFcXxOjO4PmLWzfYwVOOOn9" +
            "clqsoOYvtp3QgwjtFtlOcRG7RBuUFT7FZ+TroCDr0xXw/F7Ve1l7Ma+QbRaIoKJaAsxLj6aEsZTwTwNs3LhbGOI+jiHrLqdD31W2" +
            "gdAlFuOV7edLWOQRQyJiQVZWvC8+hy1ru2cRZs/IkN9/vEHWV9RbvQ7Hfl5Or/l1STAkkBPhBshOTSHj79pz+mfkZ8X7RkhtDiED" +
            "g4b3doMGUXfSlacdP2mwDK9jl/5Y6eRjL7I9XYscsTXMM0dWnJS3QljrQsWKwzaeLoQfUqhpVYwpp88M/Dk5LivI9nQlcmTWMM8E" +
            "M+W9Qs4AFdLQLP9d/CT4MFR8IOjjwu3r0uQQsl0dCQvstN7HbqD3DDYr9VaQM0PMFDFzzL5bZZ6fUhxkHBxy2mTIz8thzfJTtq+t" +
            "yIGDTFw8IGdMrEw63mE2dyI/Y4ZYz8p2thQ5YDe6DsyIZl1j/XC1GQIhgBzILczcjxdYDdE6hkVYuww6HoDdN3MC2OvOf4v1nGxv" +
            "g8gBnIIb3rfhXCIW4ewywwBB71jxxgNaSRcJ4CwvnZAEIdtbJ2yMWio9Do2pGt4DAXgbwzN5hPf6aq94eb+HvDKEp3Dc8O7rfgwv" +
            "hokVTra7KjwyTwnxA/l98nUsCAQw/Ha8Q9WZfepJwOt9fbrQO+kKi0AAFofJewTIdicpCBWy0q9TyiGCMIDXsEImIDx5AL+68zjk" +
            "e07g9d1yGOE6FgHwWdn+rut+zGhdZssKfQ1xLOp97/CT32YEEEuSIYA1KNMcsNhJ3eQUnkq5HN4neb2SRdbdazxuIb4X36kzfnpG" +
            "liFAPBAUAbrhH/n5IY0EObn5hge6ceLAbJg+FBJWGOcXhA0PdOPEgdY9xN5CCetyhoV2AJ+3/yZCrpNPNKDhtcU0SIBSZbRRWDAi" +
            "B4o/Ymd6d3shOKgeQF10EoMAfkqF87DWz2kui7FW/r0b7qARQDO+LQH8wJwAuMRJuB/G72bPacpq19bPfp1hnk/xgdwGiCsBrMCN" +
            "6tS1a8+dmAToajACsIKoI0BSUorh4aAQDMuDiKPrEEyag4XmVT0QwKwPaYfjMQNOZLjPb+ZRVQLgAQX0Ax8e9TpEKoY3i8sJhOfd" +
            "J8wjRD09vtMwtOwQVCo9hFMh57WjuCQC4IkVhggNgRzAazgxvJc4fBrPd1gf8E0AH+H1BJBZ5NUYCDfhzN4nhcdBqoKCsLrJxBRy" +
            "HC7ga0ZT0h8NGgoVkr4I/G7Z6KUNtd71lt/tNA4+eYdtAaMHCACWCbaCTvFiWiOfm5NHZ+kkJqZAZmY2DB5cDv36DdB2GuExKpi5" +
            "dqToEhQDrqNIS8+ExMRkSElJg9zcfCIVAr+npKZDQmIyPYOkUKsL5UANln5nxpPfTZ8ODc/BCG9VBTiMUDeFqSRWLElO6m8eJhLB" +
            "73gvAqmpGZCSkg5Dhw2HWbOugd///g+wYcMGeOCBB2DQoCGQlZUD2GjNyMim41Kyc/LosCW8Xxgpcaa7oK+qp4Nwchx5+SFITEqm" +
            "SZVp074LN9+8DJ577jnYsGEj7NhRDTt27ICNGzfC888/D7f+/FY477zzIVJUQkTJzS2g7/Re/mnyHhk6fZXvct7bgZEPv+PxPaWM" +
            "ACkyAboYqFRmVg6kpqbD9753ITz77HPQ1LQfuPzzn8/QEGZC72To338QzJu3EJ5f8SKsXfcerFq1Bu66626YctIpkJSUSocqOc0M" +
            "b2BxI+mKi0th/oKFsG3bNlXXWLKjuhqWL78NBg8aCgmJKURiJEJ8dTZC1w1MTlHaACYPxhXKO7FEjBgxmgwvy0svvUReoXevZDjn" +
            "nPMpA1FaWtvh0KEjcKS5BY4eBWhsbIK7776PMjM9I9M2Qw2l3yHweXTh2Gu69IeXqbp4kdr/1MKNN95E1Rt6sUgR6uJOH38QCNC1" +
            "HoDV2ViFYB3eu3cS/OhHl0G0rk7InqP0t76+jtx+jx69YerUM6GhsRGaW9ogWtcAdfUNUFe3D6KIaD00NDRRKHS/o0dXUl3s1sCW" +
            "UMiSl1dAZLzzrl8JuqrqepIXXniBPElaGpKWVwUB6W2LYggdGwIo9WduAbnsqiVL1Mw4evQogefo7bf/EhWEUKgI1q1/H1rbOsjg" +
            "aHjV+CoJGogIbW0dUF29E8ZWTIDkpNRASIBx5OQWQHpGNjz22F8E8+n1Zrq7ly1btsDQ8hHUtglCXyeg+ZWwWgWkGR6IF6i+z8yG" +
            "rOxceOSRP6qZIGdgc3MzjBs3kQjwk/++ATqPAiv1SsnXkSC6D+qiDVAXZd6gubkVaqp3wfjxk6gn4SdTyfg5eZCZmQtPPfW0ql/Q" +
            "snfvXjjj9DMhoXeSQYd4AN1/lxMAMxNdc/8Bg+D1199QE3/0aKehFK1duxbS0zOJKG+8+RYZVSYAL/0iIRC1tfXQ3NIKO3fuhvET" +
            "vJMAw2Rn55IOz5i0T1Bkvd0ID8M/Dx8+DJdddjn07JlA1aOsT5DQEyC5CwgQKaY+/ZQpJ0FNTY2UEUYC/Po3v6HSP3HiFKjf1wgN" +
            "jfstCKD3CPx+reIJdu5iJMBWuxUJjPeLqTGZnZ0HOdn58PzzL+j0NRMvBLCSufPmU3WA3Uyjbv7Au++sF6B0Aw3jAAEDE5GQkAwX" +
            "XHAR7N/Pu3ca+xkYCbjMvvY6IsCMGddAW3unZnyRAOT62SdDva5dQCRoaYNdu/bAhAkn0YHNaobaZCw+g6UeF8q+9NLLqk6ieC31" +
            "KE7C/fWvf4PS0j6Qnx/0Ws0IrcUIh8VeQByrAG78i6dPh5aWFjmdJHLpRznn3POJAMtuuRU6OoX6v74B6tUeQIO+IWgCToLdu/fC" +
            "pEknM0/AB15ECPpmZedBbm4IXn7lVZ2eQUtraxusWfM6LF26DKZP/y/49qmnk45nn30uzJkzD84//0LIywu5OKTDGdjUsDgOYFcF" +
            "2JSUWMDMTE1Ng1NPmwqHDh2S009iZvzW1haYMHEK9OjRC+779f3Q3nFU8gAMjAAcsvG135AER5pb4fPPv6B4GQmM4+hIDDR+Dhr/" +
            "5Vd0egYpbW1t8NvfPgATJkyGlJQMIjpDT+ry8uu09GwoQrKa5K0faCuDlLmAFBwIMnnQDM7rJOw65UNZWT/YvXu3nAc6kV1i0/4m" +
            "GDlyDPTsmQR/eORPJlUAJwA3dKNEBn5Pu18b3aeQYA9MmXwyjc9HikrV4WNe5+fmxdf4a9etg5NO+rZi6G9BKFwE5513AXmBP/7p" +
            "z/Dkk3+H3z3wIPz0pzfAyFEVkJiUShs4bPPd7jcTGAhAI4HcuC4jM4DiYEeY4ojZI3/UunpOpbGpCYYPHwW9eiXDo489Qf1/re6X" +
            "DW0FkRTKd/IELbBnz5cwbdo5NB6PBIgUlUFWTgG521dejZ/b/+3vHuRn/0N+QSHccMPP4KOPP5IfUwXbS/fcfS8NF2fl5OltI393" +
            "YTdxbaCxDSBH5iJiGsFSnsexfRyf7+jokNMVUxobG2HY0JFEgKeefgY6ASAq1Pu1ZFTRzetdvrEa4GRohP/U7qN3bNiwieYXsARm" +
            "ZedDfn4hvLpypaxKYFJVdTP07JVMJf+MM86iwR+n8s4770BJSRkjrCHPTWwWA0YC2LUBYoB1K9jLxRlC7PI9+OBDclocCRIAPQD+" +
            "K5mb5syDw4eb4fCRFtbSJ2PK9b0VuPEZaqMN0NzSDp9+ugNOPuU0KvF5ufnQp6QMVq9eI6sRmPzP/9wECb1TISExDa6//seWjWE7" +
            "efzxJ0C0kzwb64YACPa/HSQP4HbtH0E5TUSro4oBt5kVFZfCnj175HQ4EnR92AbIyQlBSmomTJ16Bmzduo0mgNCIRkObwcL423fA" +
            "qNFjISUlEwpDYUjOKoH7//KirEIggm2ba66ZDb16JUFaWhbMnbdAfsSxYFynnHIqjaKinWzbBDHAq3rzKsA3Smiu/swzvyOnwbEQ" +
            "AUaMptY4KpmYmAoDBwyBDRu2UIOQkSAWETQC4PNInpqdn0NF5XhqeUcKQpBX2B9GXvUP+O4dUXhze6OshjpW4UXQYDNnXQs9eyZS" +
            "niQlpcF99/1GfsyV3Hbb7TR5ZsxzlyDy6HoB3ghgtq8dI8VRrBtvvFFVXG7lx5ImagSOpAkYHK0qjJRCamomDBxUDhs3IQmOCgaW" +
            "DW80Ppb8mppd1O1KTc2CwlAIciMDYfSMf8Kk5S0wdF49jJ1XA298qieBW725YLhZs2bTkC5NukSKISMzB06beqajOK2eWb1mDaSm" +
            "ZRjy3DFMvIZnAhiNzxjFSmwK3H///ariVgmyEmwDDB06XCEAG7AgEqRlwcCB5bCJSMA9gWx8jQBU8ls6YNu27TBm9DgKj8bPLxoM" +
            "o2c+BxNvbYbKRfUwdnEdDJ9XB+PnfwZrttVrirhTWxHu9hPpv6Tx9hEO6/brNxBqa6NyAMeyc9cuKC4pozUJsj28wvU4gB1oeDFc" +
            "QpMvTzzxV1l/x9LQ0AhDhgyl9XTsDF1GLiQB1qUDBw6BjZs2Q1t7B/XvVcPj0LBk/I8//hSGDxvN6vyCAsgrHAijZz4Pk25tgYpF" +
            "9VC5KAqVC6MwdlEUym+KQsVNn8GajxtklSyFDWJp36+ZNRt69UxSzi/WCICTO0jozZutW/+xCko0iusjymldgpz3XiAsCnXvAYzA" +
            "+WU2xoyLJlasWCHrH1N4BhAByocxAgjv4J4gLS2DPMHGjVugra0Tams1AuAnGr+1tRN27NgJo0bh4pAMKvl5hQNYyb+tFSqr6qFy" +
            "MRq+DioX1kHFwlr6HD63Dirn7oLVn5i1CYzCde7s7IQZM2ZRyccNmDjTJi7swMWruJ7gzTffkqNwLA0NDVBuki/eEeR0MBmfEQAN" +
            "9Mor7kfTYhGAA1fOIMkGDBgCm5AErQoJovU0FYwNvm3bPoUxY7jbL4C8yEAYM/NZmLi8BSoW18FYbnwFFYuiMGYRuzdsbj1UzN0J" +
            "qxx6go7ODrjyypnU4OPj7Ji5os6MAFk6AjDvoYeduCGAs5XZ6kigTwIIjQskAS5vWuljUCV2Qlk3KC01k5aMUZuASFAHrS1tsGXz" +
            "Vhg6bKRi/DDkRgbDmKs141curlVL/1hsAyyMKiRgZMA2wbB5URg9pwZe/ZC3CcyN09nZAVdddTWVfDUPDPqaE8CtYMGwzxft/dpe" +
            "QDsE5AHUlymHD+BCjtdee03WP6ZoHqAByocOZwk1ably0GRTWgYMGjSUSICyedMWqidTUrMgXBCC/JLhMPbaF2DybS1QuZi5far3" +
            "sbQvRAJwD6AYn3uFxVEYPjcKY27aAa9+KK5X1ARHOa+44irF+Fp9bwYzAjgp9aK4JYB83whhHICty/cG/jJ6cbiICLBq1SpZf8dC" +
            "CeUEMHmfCPIEaVkwalQFPPnkU1BRobh9bPBFBkHFNSvg5F+0wLiqehhHpZ6Vdlb6meHHLK5jnkE1PiMAkWBeFCrm1MBrH7EhZO4J" +
            "uPF79kpQ0u6EAP7aAPsaGrTGsck7XIHaKQFUATrj0/+2ZQRYvXq1rL9jwYSWlzsjAAJJgOPkGRk5kJtfCGGq8wfBmFkrFLePXb0o" +
            "jMO6n5dyavkrBBA8ADe8iGFzWXWwcisjQWcH1vno9p0PyhAB0n0SYN++4Aig3xkUmwCyW5HrGR0BMrICIEBsV2dApBRyc/MgKbsv" +
            "DJ/xIkxc3gZjsKunGFJs9PHv4j3Z8HoS1MGUqj3w+kdRmH3ttTRRRdu6ZB1ID+P9QDzAvuA8gG4ySEcAPrGggI85iwY3AxtbZqdR" +
            "YUJx1Mqr6NoAJsqbAefzM7NyoX/ffvDg31bC2b/aB4OwS1eF0AjADF6vJwD+hqhSegf4yb8vjlIPoXJJE0yp+hLKJlwJaWnpyjoC" +
            "paUv5RnpI2e4SRvArRg9gP6dqi4m+SODCKBOBskeQIpENrY1sBuoeAA/BGh03gbg+mZkZpNB3nnnXYpj0+79MLmqBobMUep0oe7X" +
            "6nnF+FXM6EQWk9JfufQATFy8F0onXgm52fmUTlytk53DNoHK+WWGIAmAM5hy/F5gmAyySozR0ObAsLwKWOOTADgUHJMAtJKHGb+o" +
            "qBTeXbtWF8+Gz5tgwsIaKFdIgKVZbADyexoBoqq3UEmz9ABMWvIf6Dt5BuRmZUGoAHcCZ0HVkmUwbdq5gO0nNd9M8k7Nw4AIgLuk" +
            "1ZFAE8/D75M9uF1kqEfLu5gNlI1tBV4FrHn9dVl/x+LUA2DGk/FLSmHd+vVCDFrXal1NI4xfUK2QAId+uUfQ3D8fFyAsEr4vPQgT" +
            "l/yLjJ+XkwPhUAR6906BhQsWU9x79uylZevaauP4EqC+nhEgVr6o7zS5RxD+Z7FCgNibQ2VDi5HTf7HmBAgX0czX6z4IgBs9hw0b" +
            "YZtQMn5GFpQUl8H6996To9DJ+ppGmLAAqwNsENZTKadSTx6AlXxe77Oqopbq/ImL90DfiVdAfnY2bQFPSkqHhQuraI4BdWxpbYPP" +
            "d39BO5h0S85NEAwB6mGQ4gHs3mUJIQy3l9IIjD0ZZGl8CawKyKHlzl7lwIEDMHzEKNqSJeuBUI1fUgrrdSXfWjbsbIKJi1ibgAwt" +
            "lnoVypBwVROMn78TSsZdCvk5aPxCSE7OgGW3/Bw6Oo5CY+MBWqOI8w4tLW1QU/05jB2LJLDefKIS4C0/BFA8gIfJIHObuVgPYGZ8" +
            "DZpLYeMA2b6WWB05cgQqKsbStiz5Xdz4uGni/fc3yEENcpSqA1YlvL+zCcahJ5jLScDaBPyThoSXHoQJi7+EknE/grzsHAgXRCAx" +
            "MQ2WLVsOnZ3onfazfQn1jVBXzyagkATVO3ZBZeV4S0/g1APYjQxyD2DnGZ3AQACjBzAmQB/QSAQeIfYCvE4GccFMOPXUqbT8SXyH" +
            "avyyfrBx4yY5GEms4dW11Y0wbkE1DFa6iLxhSFh6ECZV/R/0mXiVZvyEVFi8eKlS8oXtabodSvXQ0tJOs49jaLlZOtvqLeZPOEK6" +
            "xyKAnfzrX/+GPn370zJx2TZOoXpqKrSmW8NE49sTweya1gMkpcHfnvy7rL+tyEbDMwNEz6S6/dI+sGGjvuRbzajJcXJZW91ADcMh" +
            "83AIOAoVC6NQseQATKr6N/RR6nxs8GHJX1K1DNo7Oo3GFwjAt6m1trbDZ5/V0OITRgKhziUCZMNbb74tq+NIZ5SPPvqY1lv63Tiq" +
            "EkDbHGpFAGvIBBDDJySkwD333CfrH1PExN9663JISGBDrZiROLyMxn9/Q2y370TW7miAcfOrYfCcOhiz5ABMWLAbyiZcDnlU57MG" +
            "37JluC2NlXzm9s2Nr+5XQBK0oSdAEugPqSACZNqPBNoZH+XlV16hY3QKfR6MRfZS1iyYEMAPmGLoAWZcPVPW35HwTMDDlXAZFRtD" +
            "xwZfHzosyk5iZaAs72xvgClLvoDKBf+GsvFXMLevGv/nap2Pdb2Z8bERiJ/1Ok9QT57gk0+2w8iRFbQ8DgeosHrE3pHVbKDsvczk" +
            "jjvuon2Wxnz3AoEA4pIwswaME4jhsJGCjRVtJ3BskRO/47Md0KesHyQlp0FJaV86+iUesr7mABSN+SHkZOVSyU/onQKLF98sGN+8" +
            "5OO6Q7X04+EUEgmwYfjZZ9VwxhnfoRXBBSHsHufCW2/pqwA53XZy0UUX01oLOe+9gY1bOO4FuAUy//Zf3CGnwVLEjFi7bj0MG8a2" +
            "hpX16QebNpk3+LwLe1d7ezvMunomZKRi+rGayYGFC5dAR7tJg08mQJTtNhK3qonkwLWKhw4fgQMHv4I77/wVEQCnre2qADvB/ZU4" +
            "3+GmAWhbmGnBKl8UKs8FBADcaoVbrMWTQJzIww//gTILdwbjUWoffPCB/IgqbkqPLK2trXDppZfRBlRcGIFrCObMnU+/4YFTBsML" +
            "BOAG1/Ym8A2rSluAL0uPNsChw82we89e6NNnACSnZHgmwPLlt6ttouAgbQ4NFBHcbYuTJaXw4EMP05k/drJq9Ro459wLqOWNxp88" +
            "5RSortafJCKLVwLg1qzpl/yA9urxZee5uWEa1v1w68fU5SOD7jManxFA3HhqQ4C6Jjhw8DB8+OHHUFralxanehkIqqurg4EDB0NO" +
            "jvP+vzwbaQ47AogTDHauRII2Js5W8ObmhakOHD9+MlRVLYUXX3yJlkZ/8MGHsHLla8TsqaefRe4Xt0tjSZx9/U9oNDAe0tLaCtOn" +
            "Xwo9eyWpxkcgUfHd5UOGkW7t7Z0QtWz8iUbm7l/ZpFKvbUdDIAG2bNlKR8GlpGbA22+/I6sUU2bPvp6dIBarhybazAkiVkPBguHJ" +
            "oFKk8iCQel/3LFtwwFfIMgP3oMmUrKx8yM4uoC1f/DAEHD4+97zvwapV3heSxBIq+dN/AL1pJQ/Xj+vPzgjAmT5swG7eopAAja4z" +
            "vrwBRe8JROMjDn51BDZs3EzrJTPSs2HdOmdD11z+/Ohj1J7C3pCc36qt3BhdgnUj0EukKnHwmnkB7P7g4EX50BFwySWXwpiKcVBW" +
            "1p9G88rLR8CZZ50N8+cvhHff1U/lBi04vHzR96fbL+OiM4txyXkmDBk8HD74YCsNAvHunt74VtCT4KvDLfDW2+/SkrX8vDB88smn" +
            "smqWgoUBD9mwHfr1SgAlnEoAZ3WGW7BSVhDC494L4eZlt9BRaNFolM7Fwy1gXSFHmpvhwgunU8mP6Uap/kQSoCdgq43xiBqjoe2g" +
            "EaC5pQOefvoZ6s5iPY7j+Uzs2y94MhnmGc6H2LbmEbF+twDGq3kAj5EQOAsNcWh1LLbs8XDkmTNn0S6arhIs+RdeeLHq9vV6S2lQ" +
            "f8O0CNvQNm4iEuBZQ9zIWC2IRteuxfZBI7R34K5ePPG0J5w29XQ6DQ2Ff5rJ3ffcS0fL42yoaHy1OhbvmepvDzFOpRFoUgXYwKoN" +
            "IENsZPH/VtmrdzKcfvpZ8MXeL+R0By6HD6Pxv09bqt0ue9f2ImbTPoONm7dQm6C2Tn8UnTUaqEGIJ5R9/+JLqJ2DR8JwMSPA4SNH" +
            "4Lrrfkz64iiomVFjegOXsG4DuIGFUnzlqQjMVDz5A1f8bN6yWc6DwOSrrw7R4Uu9e+PQqbl+sYBEjxQyTzBg4BB47/2NbFeywdgC" +
            "1DMLG+DQoWaqQvAwKvR+2mno6P45AVhVsHPnLjj5lFOhJ+4tDBl1QXDjB1ldeyaAPBkkg/2GCusJwEmAXS5scMkncrExcd0t17J/" +
            "/wGYdvY5rOR7NL6WNuYJUN/+/QfC+vfepwki0ehaA1FfReDxSDNnXgs9eiTA8OGj4eBB864tdg0HDBhMvSKWX0Y94gXPBODQGZ62" +
            "hvEtYpwI3PD6KgEzNTMrnyZIHnroYTlP3IlAGJwzP/W002nUrMin8Vn6+NZ07CJm0h7/N95ggzkNjU1au0A4sRQJgfLE43+HjIxc" +
            "+Na3EuC+X5ufDoLb6LGHkJ6WTWMR8vvjDd8EQKilXtluJLpcNQPpWqoSlIGi5KR0mDXrWvjiC7ftAr2rWLHiBRg6dKTlqhyvUNMX" +
            "YXsP8Ii3X/7yTti//yC0tx+FAwcP0TKxpqaDdD4xerB//ONZKCoqo1HN70z7Lh1+KQqu8P3Zz/4XUlMyIDcHl3ih8YPT2SkCIYAK" +
            "+sfEzMjsOxqaE0L/HytF4EkaiQkp0LfvALj55ltiDgHLgjNsP7jkMkhNyaRj3bEbZ9DNJzQSFNNhkrjmYeppZ8Kjjz4GWz/8CHbt" +
            "2g3bt1fDq6+uhNnX/Zj6/DjPgCubxFnR2tr/wL333gfDho2kmUecgaRRU2VypqsRLAEIvN6XCcB+49fap1Il4Hh8TogyBdsGOGKH" +
            "VQOuC8BMw7kE3JCJR85++eWXNKlCw8hTz4DMjGxag4D/WCKepUhu5+DIHp5TgCuT8R8+YD2OuuDkWkFBBC6//ErYvv1T+tcyjz/x" +
            "BHWB8X8eYcMUj6RlZwiwfPDbVvEKhQAmcwG+oDe63ijStXByNScCziTixAkOgeIECGba2LETYPLkk2H06LFQWtafFolgIy8tNUsp" +
            "RWzVjVGXYMGNH0KPprR18ERvPP4FV+violg82RMXsJzy7dNodXM+ri1MSmP/1IoOe9QKgBx/V0MZBwiaAGbg1QP7Lt7n4O0F0XuE" +
            "QuhyC2n+ICMrD7KyCyAvv5CqDdUtKxC/xwviO82+c91Rv+wcJEWYRkK1dPEwx974qAMjgDwZpAAbUiLk32NDb0yt3leMblLviQRg" +
            "mWRsM2jQu+R4E8DsXfI1S7Osp0hs7Tk5foKHfPYyGshBBIj138O9gyVaaxOIpUCvrN54du5RTySjAeILM8Mb3633cDzdclwGmAz1" +
            "xht6AgSigOwtmDHlDDNkmnLkrPH9DnThz5uGdwg5XIw4zNOghXE8Wie+N8Y7TWES3rG35pNBbLEBu2FIVAAIK6uFbQnAIRvCCYTn" +
            "LQ9tsIBX92lMg7vwKui9PgjgJxz3ACi6yLxGyMMa2gwuCSDfcwKfenslgi6My7C62T0v+rt9XvQO9Kl4AB0BvMKhMmK97SV8ULB0" +
            "k1b34wGXM5RaOK6je13l6tmEAO4ZqQ5iuAijQvAWlkYxgZtnTzTQcfH82mc+GAkgGlF0jd04IaESQB1FUwkg1+PBI97xW8HPe/2E" +
            "DSJ80FAJoB1BroxLU+k/vpTtRvBQCcBXnrL6RSDBccbYbgQH9PoqAeTDGBi6jf91gZeCil5fJQBKt8G/WdAZnxHAG5OOa3jta5/w" +
            "EMYAuHTFfHo3ugZYkO0LswkBUIwPHnvYJ8QGXsN9AyDbXRX1oZgMsochrHztBF7CyO/urgJMIdtdJ+ogEIdJBGbwZXSLZx2NRMph" +
            "5etYENPpNqzf8GI+C/EY8tIOSjg1TIywsr0NYlAoRoSBQFTe7ftMEu6IOGZxeIWJDl7gWm+Ey3fK9jYVtwQweAwXrlfHXAfvMoWP" +
            "sPoqw3kcbKTUZ2GRwzgIb6mvg7CynS3FU6KcPmcGt+/6OsPMaB7SrU6ruwgr29lWYhnFwESbZ2UYSr2PjNDBYXjeTTKkweTZWFDj" +
            "MvnNDK7qdydwGJ9sX0ciRxIPBJ4h3TBAtqtj0UXkooR3I3j4KSiyXV2JGpHoNn0o0w1n8GNwEbI9PYmurhahvigYZU9ImOZX10C2" +
            "oy8xGJ8SJCeKXbs9ksUMgZSAIOIIAsdAD9l+gYlMAn2V0PUJ7YYRss0CF51LE0jAukPaffGZY1EKvmmQ7RRXYUblrhqPfTGpIgwe" +
            "ohvxgmyfLhNLg8swUbob/iHb45iJFQnwDN5ChEMS8H2K8v2vDXzo7qbhK+f/cSM6D1B0DKoBv+/xE95PWIeQ8/u4ljz8L1e41CwW" +
            "AfhvInnkZ+zgJUyQ4f3EoaYZv+tJhMv08AgaOV+7pVsCk/8HJabbIEuMt/oAAAAASUVORK5CYII=";

        public static Bitmap GetLogoBitmap()
        {
            lock (LogoLock)
            {
                if (_logoBitmap != null) return _logoBitmap;
                byte[] bytes = Convert.FromBase64String(LogoPngBase64);
                using (var ms = new MemoryStream(bytes))
                using (var loaded = new Bitmap(ms))
                {
                    _logoBitmap = new Bitmap(loaded.Width, loaded.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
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
            if (g == null || bounds.Width < 2f || bounds.Height < 2f) return;
            Bitmap bmp = GetLogoBitmap();
            if (bmp == null) return;

            GraphicsState st = g.Save();
            try
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(bmp, bounds);

                if (darkRim)
                {
                    var rimRect = new RectangleF(bounds.X + 0.5f, bounds.Y + 0.5f, Math.Max(1f, bounds.Width - 1f), Math.Max(1f, bounds.Height - 1f));
                    using (GraphicsPath rp = Theme.CreateRoundedRect(rimRect, bounds.Width * 0.235f))
                    using (var pen = new Pen(Color.FromArgb(46, 255, 255, 255), 1f))
                    {
                        g.DrawPath(pen, rp);
                    }
                }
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
                const int size = 32;
                using (var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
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