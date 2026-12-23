using System;
using System.Collections.Generic;

namespace CapsulDock.Services;

/// <summary>Точка головы: место в долях радиуса шарика (Y вниз), глубина, яркость, размер и белизна.</summary>
public readonly record struct OrbDot(double X, double Y, double Z, double Light, double Size, double White);

/// <summary>
/// Точечная голова шарика — перенос утверждённого макета (orb.js) с теми же числами. Чистая логика без WPF:
/// <see cref="Light"/> и <see cref="White"/> — карты яркости и белизны 72×66 со снимка-образца, контуры сняты по краям.
/// Единица — радиус шарика, Y вниз.
/// </summary>
public static class OrbHead
{
    private const int MapWidth = 72, MapHeight = 66;

    private const string Light =
        @"20000111100000000000000000258;>BEDBBCDB@><9420000000000000000000016?L[e]" +
        @"1000000011000000000000000026;AHQUSPOQRNIB=95311000000000000000000015=K[c" +
        @"000000000000000000000000005<FQYbffcceea[TKA96421000000000000000000015<JZ" +
        @"00000000000000000000000003=JWbilllllllkjh`SF=8421000000000000000000004<J" +
        @"0000000000000000000000002:J[gklllllllllllleZL@8310000000000000000000004<" +
        @"0000000000000000000000018EVellklllllllkllllk^M>6200000000000000000000004" +
        @"000000000000000000000005BQ^hllklllllllllllllj[I<510000000000000000000001" +
        @"10000000000000000000001;KYaillkljkllllllllllliXE931000000000000000000000" +
        @"00000000000000000000004CS]cilljkllllllllllllllgP>52000000000000000000000" +
        @"00000000000000000000019JW^dhkkjklllllkkklllllll[E93000000000000000000000" +
        @"0000000000000000000003@QY]chjjikklllljihjkjklllfP=5100000000000000000000" +
        @"0000000000000000000006FVY[bgijihikllihihhijlllll[D8200000000000000000000" +
        @"0000000000000000000019KXZZ_eijifgjkkiijjijllllllgN<400000000000000000000" +
        @"000000000000000000002<PXYZ^cghhhhijjjllljklllllllWA610000000000000000000" +
        @"000000000000000000003@TXY]_bfhikjgfgijkjiiihjllll`E710000000000000000000" +
        @"000000000000000000004CVWW_abgkkkjfefhgghffefjllllgK920000000000000000000" +
        @"000000000000000000004DVUU]`bgllljfffhffifedhkllllkQ<30000000000000000000" +
        @"000000000000000000004DUTSZ_bfklkgegefefjigfkjillllX@40000000000000000000" +
        @"000000000000000000005EUTSZaccfgfcbeddceijiilgdilll^D51000000000000000000" +
        @"000000000000000000005FWUS[bdcbbbcbeddbdgihikgfjlllcH72000000000000000000" +
        @"000000000000000000005GYURX`efeccfefffcdfhggjhhkklleL93000000000000000000" +
        @"000000000000000000006GYTPT[aehfdgfefdcccggefgjljklgO;3000000000000000000" +
        @"000000000000000000016GYTOSZ]aefdefed````fgdcfllkklhQ;3000000000000000000" +
        @"000000000000000000016EYVORY[_ddddded_`bacgeadjllllhQ;3000000000000000000" +
        @"000000000000000000004CXWOQY^`defdccdbefdcfd_behlllhP<3000000000000000000" +
        @"000000000000000000003@UXPQZ^`dghghedeghedfb]_bglllhO;3000000000000000000" +
        @"000000000000000000002=QXQPX^aehhgjhdefeceea^`bjlllfM:2000000000000000000" +
        @"0000000000000000000019KWQMU^adggeihcccdbefdacdjlllcI81000000000000000000" +
        @"0000000000000000000006EUQKS^acdedfeaa`bbeffefgikllaF61000000000000000000" +
        @"0000000000000000000004@RTLR]abbcdeebba`bfghhhghlll]C51000000000000000000" +
        @"0000000000000000000002;MUNP[abbcdfheffcdggffghklllW@41000000000000000000" +
        @"00000000000000000000017FTROV]`adeefeggeeefecehllliQ=40000000000000000000" +
        @"00000000000000000000004@PUNPW]aeededecceeeebdhkklcJ920000000000000000000" +
        @"00000000000000000000002:JUONQY`ecdfecacegfedegjlk^F710000000000000000000" +
        @"000000000000000000000016CQROOV_eccfec_adgfeefgjkhVA510000000000000000000" +
        @"000000000000000000000003<KVURU]cabefea`befddhhjkcM<400000000000000000000" +
        @"0000000000000000000000027DW[TT[a`bdfgdddggedfhhj]F8200000000000000000000" +
        @"0000000000000000000000014?T^VTY^`aceffggffecdfijZB7200000000000000000000" +
        @"0000000000000000000000003;O]YUW[^abdefggdbbcdgllXA6200000000000000000000" +
        @"00000000000000000000000038JY[WUX]bceggeeecdefillXA6200000000000000000000" +
        @"00000000000000000000000026ETZYVW[bdfijecfghhfkllYB7200000000000000000000" +
        @"00000000000000000000000015BPVXVW[aefilfbegjiilllZB7200000000000000000000" +
        @"00000000000000000000000014@MQSTTY_dfhkgcegiillll[D8200000000000000000000" +
        @"00000000000000000000000006COMORUY_bcffcddfilllll_G9300000000000000000000" +
        @"00000000000000000000000018GPLMRWZ]_aca_acdillllleN=400000000000000000000" +
        @"0000000000000000000000001;KPLNQUY[]`b`^_adjlllllkYC610000000000000000000" +
        @"0000000000000000000000003?QTMLORUXZ[^`abdfkllllllcJ:41000000000000000000" +
        @"0000000000000000000000006FXXNKOPQSVX[adgklllllllliR?62100000000000000000" +
        @"000000000000000000000002<N^[NJNOOQTW^fiklllllhefjl[G:4210000000000000000" +
        @"000000000000000000000017DWb`RHJMNRUX_gjklllkhb]]flfRA8411000000000000000" +
        @"00000000000000000000015?M^dcYHEHMTWZ_eillllldZSVcll`N@842000000000000000" +
        @"0000000000000000000016?KUadb[LEDJSYZ]dilllllbSKScllj[NA95210000000000000" +
        @"000000000000000000017@JSZbdc^OFAEPXZ_gllllliYJGUflllf]OD;641100000000000" +
        @"00000000000000000149BMRV[adfdRC<>JUZcjlllll`ODGZllllhf_TH?:6321000000000" +
        @"000000000000000137>ENWXX[_beeSC;;ERZcjlllliXGBJ^llllhhe^UNG>964200000000" +
        @"0000000000001358<AGLSZZY]_`baVH?:?MZbgllllbOBAO`klllfhf][ZULE?;731000000" +
        @"0000000000147=>BHKLNU[Y[_```^ZRD;;FU`ekllhXE=BSbjlllfih_[][ZTLHA85310000" +
        @"00000000148<@GHHNPNQWZX[___^]`[K=9?N]fjllbO@;CVdllllijhb^^]^[UUKA?;75310" +
        @"000000257:?DGLLLRRMPYZXZ__[[`ecUC9:FXdjll_J<;EXcjllliggc]]YZ[[YPHIEA@<83" +
        @"000038:?@ACFILMMRRMPY]]]`]ZZ_bb]K<9BTajll[F;=K_filllcbef_[WV[_ZQJLLLLHC:" +
        @"00006=?BCCFEHLNNPRQRW]__`[XWVUW[RB<CR^illYE=APbegllj`bffa^VUZ[UPIKKILKH=" +
        @"000049:<=?C@BILKJOSTTX^^^[XUQMNUTKFJU`jljYICHU][`klh_cfb^[PQUSKICBA>AB@8" +
        @"0000023457989=@?>DLOORWY[[WUQNPVYUPQX`egcXOLQ[[UXbhd^]]YTOFFHE?=:8757763" +
        @"000000000121235458@EGILQVWTRPQRVYUPORUWWURPOT[XSSX][XSNJGC=;:96532101110" +
        @"0000000000000000039>??AJQPLIJPRRQMHFEEEFEEFGKPPPPNOPROF?=<;7432100000000" +
        @"0000000000000000027:99<HOKCAGQRMHCA?==<<;;=?CHKOQIEGKME;9997200000000000";

    private const string White =
        @"000000000000000000000000000000000000000000000000000000000000000000000000" +
        @"000000000000000000000000000000>MNJBAGJG>00000000000000000000000000000000" +
        @"00000000000000000000000000005HPY[ZWW[]][XQA00000000000000000000000000000" +
        @"0000000000000000000000000004CNTY]^^_accegf_O8000000000000000000000000000" +
        @"000000000000000000000000000=FJNSX]_bdeehlljeYD00000000000000000000000000" +
        @"000000000000000000000000003<BDFMU[_beggillllg[B0000000000000000000000000" +
        @"0000000000000000000000000019@BDKSZ`dfhjjlllllhY<000000000000000000000000" +
        @"0000000000000000000000000006@CGLRY`egjkkllllllhT000000000000000000000000" +
        @"0000000000000000000000000002>DHOU[behklllllkllla@00000000000000000000000" +
        @"00000000000000000000000000009CJRX^cfijlllllllllhP00000000000000000000000" +
        @"00000000000000000000000000006AJSZ_cfhjlllllllllk]60000000000000000000000" +
        @"00000000000000000000000000004@IRY_defillllllllllfJ0000000000000000000000" +
        @"00000000000000000000000000002>IPW^cefjlllllllllljW1000000000000000000000" +
        @"00000000000000000000000000000<FQW]adhlllllllllllk_=000000000000000000000" +
        @"00000000000000000000000000000<GRXZ^bhlllllllllllkcH000000000000000000000" +
        @"00000000000000000000000000002>GPVX[`fklllllllllkjfP000000000000000000000" +
        @"00000000000000000000000000003?GOUX[`fjllllllllljigV000000000000000000000" +
        @"00000000000000000000000000003?FLQV[`eikllllllllhff[900000000000000000000" +
        @"00000000000000000000000000002<ADJS[_dgikllllljkfce_C00000000000000000000" +
        @"0000000000000000000000000000289<FRZ_cfhikllllkkeac`I00000000000000000000" +
        @"00000000000000000000000000008<9:FRZ_ceghklllllkc^a`L00000000000000000000" +
        @"00000000000000000000000000007=;8COX^`cfgkllllllb[]^M00000000000000000000" +
        @"00000000000000000000000000003:96>LW[[_cfjllllllbY[[O00000000000000000000" +
        @"00000000000000000000000000001655;HTZY]behkljklkcXXZL00000000000000000000" +
        @"00000000000000000000000000020247;DOXZ`cehjihiiiaWUVH00000000000000000000" +
        @"00000000000000000000000000100039=FKSZ`cdghgeffg_SQTE00000000000000000000" +
        @"00000000000000000000000000000038;FJOX^`aegedefg]POQ@00000000000000000000" +
        @"000000000000000000000000000000046AGLTZ_`effeeef[NMN700000000000000000000" +
        @"000000000000000000000000000000003;BHRX]`deeffebWLMK000000000000000000000" +
        @"00000000000000000000000:3000000006?GRW[_cdeffc^ULLG000000000000000000000" +
        @"00000000000000000000000>:000000006@HSY[^acddda[RKJ@000000000000000000000" +
        @"0000000000000000000000078000000006=EPWZ[^abab_XMGE5000000000000000000000" +
        @"0000000000000000000000004000000016;BLRVY[^`aa^VIC?0000000000000000000000" +
        @"0000000000000000000000000000000005<BINSXZ]_`^ZQFA90000000000000000000000" +
        @"0000000000000000000000000000000002:@FJPUY[[][VNE>00000000000000000000000" +
        @"00000000000000000000000000000000006?FIMQVYXYYSJC<00000000000000000000000" +
        @"00000000000000000000000000000000004@IKPSWYXVUOHE:00000000000000000000000" +
        @"00000000000000000000000000000000004AJNQTUVVSQMKJ<00000000000000000000000" +
        @"00000000000000000000000000000000002@JNPRQQRQPORQ?00000000000000000000000" +
        @"00000000000000000000000000000000000=JOMOPPRSQSWVD00000000000000000000000" +
        @"00000000000000000000000000000000000;JQMLPRTTRV[YG00000000000000000000000" +
        @"000000000000000000000000000000000008FOLKOQSSSX[YH00000000000000000000000" +
        @"000000000000000000000000000000000003>HIJLNPQVZ[YK00000000000000000000000" +
        @"0000000000000000000000000000000000006=AGHILQVYYYO00000000000000000000000" +
        @"000000000000000000000000000000000000015?CCIOQRTXT>0000000000000000000000" +
        @"0000000000000000000000000010000000000006:>GNPNPVYN1000000000000000000000" +
        @"0000000000000000000000000090000000000016:>FNQOOW^ZB000000000000000000000" +
        @"00000000000000000000000004A800000000004;ACHNQNMV_aR200000000000000000000" +
        @"0000000000000000000000000<E=00000000059AFIJLNJIR_g_G00000000000000000000" +
        @"0000000000000000000000000?FE80000000059@GMMIHEDM`khZC0000000000000000000" +
        @"0000000000000000000000004>BIH1000000029AIONHE=:KbllgZG000000000000000000" +
        @"00000000000000000000000028=EL?10000004=GLONID50NellldYB00000000000000000" +
        @"00000000000000000000000214:DMG;000000=GNNMLG:02Xhlllg`SC0000000000000000" +
        @"000000000000000000000100016DRI0000006COUQMI?00=_klllgc]VH<40000000000000" +
        @"000000000000000000000400002@ND0000006BPVROI700Icllllfd`[VTQ>000000000000" +
        @"0000000000000000000000000008CA6000004<JSSPH000Veklllfeb[X[[QH60000000000" +
        @"00000000000000000000000020039DG7000039DPTOB00=]fklllfgf^[][[TIG=00000000" +
        @"00000000000001000000000041006GQG00005:AKOJ800Gaillljgiid`_[[UNOG6:000000" +
        @"00000000000000000000000083009JTR80003;BKNF000Ndillligiihb`[WUQOH>G>9:000" +
        @"000000010000000000000002;5008ENRA00009FOOD000Rehjlkgcgjkeb[VWVPH@GEHJC?3" +
        @"000002000000000000000004<80001<G@00009IRP@000M^aejhc^fklif^YZXPNFIGAGGG>" +
        @"000000000000000000300004=:00000780003@MSO<000ENMXcc][ekjhe[ZZUKNEB=08<90" +
        @"000000000000000000000003<;00000052019CLNH8006EB:FVYTT[dc`[MMND8;20000000" +
        @"0000000000000000000000005600000031002:@A<2007?804CKHGHLOLD00000000000000" +
        @"000000000000000000000000000000000000000000000000001476000000000000000000" +
        @"000000000000000000000000000000000000000000000000000000000000000000000000";

    private static readonly (double Y, double X)[] LeftEdge =
    {
        (-0.6004, 0), (-0.5955, -0.076), (-0.5844, -0.1185), (-0.558, -0.1808), (-0.5113, -0.2233), (-0.4324, -0.2659), (-0.3525, -0.2871),
        (-0.2721, -0.2947), (-0.1909, -0.2856), (-0.1089, -0.2552), (-0.0266, -0.2203), (0.0553, -0.1914), (0.1366, -0.1808), (0.1849, -0.1838),
        (0.2168, -0.1929), (0.2641, -0.2203), (0.3101, -0.278), (0.3552, -0.357), (0.3846, -0.4254), (0.4101, -0.5089), (0.4337, -0.6001),
        (0.4595, -0.638), (0.4841, -0.5545), (0.5096, -0.2962),
    };

    private static readonly (double Y, double X)[] RightEdge =
    {
        (-0.5981, 0.0532), (-0.5878, 0.1063), (-0.5732, 0.1443), (-0.5421, 0.1929), (-0.492, 0.2309), (-0.4096, 0.2689), (-0.3278, 0.2932),
        (-0.2466, 0.3054), (-0.1658, 0.3054), (-0.0858, 0.2871), (-0.006, 0.2659), (0.0742, 0.2522), (0.1549, 0.2507), (0.2036, 0.2552),
        (0.2364, 0.2689), (0.2868, 0.3145), (0.3383, 0.3843), (0.391, 0.4861), (0.4279, 0.5925), (0.4626, 0.7246), (0.4904, 0.7338),
        (0.5128, 0.6153), (0.5267, 0.4482), (0.5361, 0.3266),
    };

    /// <summary>Впадины шеи: клинья между мышцами.</summary>
    private static readonly (double X, double Y)[][] Holes =
    {
        new[] { (-0.155, 0.2604), (-0.1261, 0.2713), (-0.0532, 0.36), (0.0046, 0.4545), (0.0015, 0.4932), (-0.0562, 0.4907) },
        new[] { (0.2476, 0.2678), (0.2203, 0.2861), (0.1565, 0.3802), (0.1048, 0.4911), (0.1443, 0.5138), (0.199, 0.5016) },
    };

    /// <summary>Плотная голова для большого шарика и редкая для маленького; между ними плавный переход.</summary>
    public static readonly OrbDot[] Fine = Build(0.0112), Coarse = Build(0.02);

    public static double Left(double y) => Edge(LeftEdge, y);
    public static double Right(double y) => Edge(RightEdge, y);

    private static double Edge((double Y, double X)[] list, double y)
    {
        int i = 0;
        while (i < list.Length - 2 && y > list[i + 1].Y) i++;
        (double Y, double X) p = list[i], q = list[i + 1];
        return p.X + (q.X - p.X) * Math.Min(1, Math.Max(0, (y - p.Y) / (q.Y - p.Y)));
    }

    private static double Read(string map, double x, double y)
    {
        double u = Math.Min(MapWidth - 1.01, Math.Max(0, (x + .72) / 1.44 * (MapWidth - 1)));
        double v = Math.Min(MapHeight - 1.01, Math.Max(0, (y + .62) / 1.18 * (MapHeight - 1)));
        int i = (int)u, j = (int)v;
        double a = u - i, b = v - j;
        double At(int r, int c) => (map[r * MapWidth + c] - 48) / 60.0;
        return (At(j, i) * (1 - a) + At(j, i + 1) * a) * (1 - b) + (At(j + 1, i) * (1 - a) + At(j + 1, i + 1) * a) * b;
    }

    private static bool InHole(double x, double y)
    {
        foreach ((double X, double Y)[] poly in Holes)
        {
            bool hit = false;
            for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
            {
                (double X, double Y) p = poly[i], q = poly[j];
                if (p.Y > y != q.Y > y && x < (q.X - p.X) * (y - p.Y) / (q.Y - p.Y) + p.X) hit = !hit;
            }
            if (hit) return true;
        }
        return false;
    }

    /// <summary>Порядок обращений к <c>Rnd</c> важен: он тот же, что в макете, поэтому и точки те же.</summary>
    private static OrbDot[] Build(double gap)
    {
        var dots = new List<OrbDot>();
        long seed = 11;
        double Rnd() => (seed = seed * 16807 % 2147483647) / 2147483647.0;
        double Jitter() => (Rnd() - .5) * gap * .35;
        void Add(double x, double y, double light, double white, double size)
        {
            double l = Left(y), r = Right(y), half = (r - l) / 2, k = (x - (l + r) / 2) / (half == 0 ? 1 : half);
            dots.Add(new OrbDot(x, y, Math.Min(.36, half) * Math.Sqrt(Math.Max(0, 1 - k * k)), Math.Min(1, light), size, Math.Min(1, white)));
        }

        double top = LeftEdge[0].Y, end = LeftEdge[^1].Y;
        for (double y = top; y < end; y += gap * .87)
            for (double x = -.7; x < .75; x += gap)
            {
                double px = x + (Rnd() - .5) * gap * .9, py = y + (Rnd() - .5) * gap * .9, n = Rnd();
                if (px < Left(py) || px > Right(py) || InHole(px, py)) continue;
                bool wing = py > .24 && (px < -.24 || px > .29);
                double b = Read(Light, px, py), w = Read(White, px, py);
                if (Rnd() > (wing ? .1 + b * .75 : .45 + b * 1.1)) continue;
                Add(px, py, Math.Max(wing ? .4 : .12, b * (.68 + .5 * n)), w * (.65 + .6 * Rnd()), .75 + .35 * n);
            }
        // кромка головы и шеи: слева тонкая цветная линия, справа яркая почти белая
        for (double y = top + .004; y < .235; y += gap * .33)
        {
            Add(Left(y) + gap * .25 + Jitter(), y, .55 + .25 * Rnd(), .12, .7);
            Add(Right(y) - gap * .3 + Jitter(), y, .8 + .2 * Rnd(), .75, .85);
            Add(Right(y) - gap * .95 + Jitter(), y, .65 + .3 * Rnd(), .6, .75);
        }
        // светлые жилы вдоль впадин
        foreach ((double X, double Y)[] h in Holes)
            for (double t = 0; t < 1; t += gap * 2.2)
            {
                (double X, double Y) p = h[0], q = h[^1];
                Add(p.X + (q.X - p.X) * t + (Rnd() - .5) * gap * 2.6, p.Y + (q.Y - p.Y) * t + (Rnd() - .5) * gap, .7 + .3 * Rnd(), .6, .8);
            }
        return dots.ToArray();
    }
}
