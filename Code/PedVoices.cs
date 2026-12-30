using System;
using System.Collections.Generic;
using Sandbox;

namespace GTA3;

/// What the people say. The sound bank's samples from 459 up are their voices, in runs by who's speaking
/// and why; which model has which voice is the game's. Several voices for one model: each person keeps one.
static class PedVoices
{
	/// Model = why:first sample:how many, ... with | between its voices.
	const string Table = """
		army=chase:623:15|chase:638:15
		b_man1=abuse:1303:6,chat:1309:6,dodge:1315:4,fight:1319:4,gunpanic:1323:3,carjacked:1326:2,mugged:1328:2,run:1330:5|abuse:1335:6,chat:1341:6,dodge:1347:4,fight:1351:4,gunpanic:1355:3,carjacked:1358:2,mugged:1360:2,run:1362:5
		b_man2=abuse:2351:5,chat:2356:5,dodge:2361:4,fight:2365:5,gunpanic:2370:3,carjacked:2373:2,mugged:2375:2,run:2377:5
		b_man3=abuse:1303:6,chat:1309:6,dodge:1315:4,fight:1319:4,gunpanic:1323:3,carjacked:1326:2,mugged:1328:2,run:1330:5|abuse:1335:6,chat:1341:6,dodge:1347:4,fight:1351:4,gunpanic:1355:3,carjacked:1358:2,mugged:1360:2,run:1362:5
		b_wom1=abuse:1895:5,chat:1900:7,dodge:1907:6,gunpanic:1913:4,carjacked:1917:2,mugged:1919:2,run:1921:4,shocked:1925:4|abuse:1929:5,chat:1934:7,dodge:1941:6,gunpanic:1947:4,carjacked:1951:2,mugged:1953:2,run:1955:4,shocked:1959:4
		b_wom2=abuse:1895:5,chat:1900:7,dodge:1907:6,gunpanic:1913:4,carjacked:1917:2,mugged:1919:2,run:1921:4,shocked:1925:4|abuse:1929:5,chat:1934:7,dodge:1941:6,gunpanic:1947:4,carjacked:1951:2,mugged:1953:2,run:1955:4,shocked:1959:4
		b_wom3=abuse:1742:7,chat:1749:7,dodge:1756:6,gunpanic:1762:5,carjacked:1767:4,mugged:1771:3,run:1774:6,shocked:1780:4
		cas_man=abuse:1528:7,chat:1535:7,dodge:1542:4,eying:1546:5,fight:1551:4,carjacked:1555:3,mugged:1558:4
		cas_wom=chat:2945:4,dodge:2949:3,carjacked:2952:2,mugged:2954:1,abuse:2955:8,shocked:2963:2,gunpanic:2965:2,run:2967:2
		const1=abuse:2614:4,chat:2618:7,dodge:2625:5,eying:2630:3,fight:2633:5,gunpanic:2638:3,carjacked:2641:1
		const2=abuse:998:5,chat:1003:4,dodge:1007:5,eying:1012:4,fight:1016:5,gunpanic:1021:3,carjacked:1024:2
		cop=arrest:459:6,chase:465:7|arrest:472:6,chase:478:7|arrest:485:6,chase:491:7|arrest:498:6,chase:504:7|arrest:511:6,chase:517:7
		criminal01=abuse:2309:5,dodge:2314:6,fight:2320:5,guncool:2325:4,carjacking:2329:1,mugging:2330:2
		criminal02=abuse:2332:4,dodge:2336:5,fight:2341:4,guncool:2345:3,carjacking:2348:1,mugging:2349:2
		ct_man1=abuse:1863:6,chat:1869:7,dodge:1876:6,eying:1882:3,fight:1885:5,gunpanic:1890:3,carjacked:1893:2
		ct_man2=abuse:1163:6,chat:1169:6,dodge:1175:5,eying:1180:3,fight:1183:6,gunpanic:1189:2,carjacked:1191:2
		ct_wom1=abuse:2249:5,chat:2254:6,dodge:2260:5,gunpanic:2265:3,mugged:2268:2,shocked:2270:1
		ct_wom2=abuse:2221:7,chat:2228:7,dodge:2235:6,carjacked:2241:2,mugged:2243:2,shocked:2245:4
		docker1=abuse:1398:4,chat:1402:5,dodge:1407:4,eying:1411:3,fight:1414:3,gunpanic:1417:2
		docker2=abuse:596:6,chat:602:5,dodge:607:5,eying:612:3,fight:615:5,gunpanic:620:3
		fan_man1=abuse:1062:5,chat:1067:6,dodge:1073:4,fight:1077:3,shocked:1080:2|abuse:1082:5,chat:1087:6,dodge:1093:4,fight:1097:3,shocked:1100:2
		fan_man2=abuse:1062:5,chat:1067:6,dodge:1073:4,fight:1077:3,shocked:1080:2|abuse:1082:5,chat:1087:6,dodge:1093:4,fight:1097:3,shocked:1100:2
		fan_wom=abuse:1026:5,chat:1031:6,dodge:1037:4,mugged:1041:1,shocked:1042:2|abuse:1044:5,chat:1049:6,dodge:1055:4,mugged:1059:1,shocked:1060:2
		fatfemale01=abuse:1367:6,chat:1373:7,dodge:1380:5,gunpanic:1385:4,carjacked:1389:2,mugged:1391:2,shocked:1393:5
		fatfemale02=chat:2913:8,dodge:2921:6,carjacked:2927:2,mugged:2929:2,lost:2931:2,abuse:2933:8,shocked:2941:4
		fatmale01=chat:2878:9,dodge:2887:9,carjacked:2896:3,mugged:2899:3,lost:2902:2,abuse:2904:9
		fatmale02=abuse:1963:6,chat:1969:8,dodge:1977:7,carjacked:1984:4,lost:1988:3,mugged:1991:3
		fbi=chase:548:6|chase:554:6|chase:560:6
		female01=abuse:1458:7,chat:1465:8,dodge:1473:6,gunpanic:1479:2,carjacked:1481:2,mugged:1483:3,run:1486:2,shocked:1488:4
		female02=chat:2945:4,dodge:2949:3,carjacked:2952:2,mugged:2954:1,abuse:2955:8,shocked:2963:2,gunpanic:2965:2,run:2967:2
		female03=abuse:1492:6,chat:1498:5,dodge:1503:6,gunpanic:1509:5,carjacked:1514:3,mugged:1517:3,run:1520:4,shocked:1524:4
		gang01=abuse:2476:6,chat:2482:7,dodge:2489:5,eying:2494:3,fight:2497:5,carjacked:2502:2,carjacking:2504:2|abuse:2506:6,chat:2512:7,dodge:2519:5,eying:2524:3,fight:2527:5,carjacked:2532:2,carjacking:2534:2|abuse:2536:6,chat:2542:7,dodge:2549:5,eying:2554:3,fight:2557:5,carjacked:2562:2,carjacking:2564:2
		gang02=abuse:2476:6,chat:2482:7,dodge:2489:5,eying:2494:3,fight:2497:5,carjacked:2502:2,carjacking:2504:2|abuse:2506:6,chat:2512:7,dodge:2519:5,eying:2524:3,fight:2527:5,carjacked:2532:2,carjacking:2534:2|abuse:2536:6,chat:2542:7,dodge:2549:5,eying:2554:3,fight:2557:5,carjacked:2562:2,carjacking:2564:2
		gang03=abuse:2442:7,chat:2449:8,dodge:2457:4,eying:2461:3,fight:2464:5,guncool:2469:3,carjacked:2472:2,carjacking:2474:2
		gang04=abuse:2442:7,chat:2449:8,dodge:2457:4,eying:2461:3,fight:2464:5,guncool:2469:3,carjacked:2472:2,carjacking:2474:2
		gang05=chat:2969:5,dodge:2974:4,carjacked:2978:2,carjacking:2980:2,fight:2982:4,eying:2986:4,guncool:2990:4,abuse:2994:5|chat:2999:5,dodge:3004:4,carjacked:3008:2,carjacking:3010:2,fight:3012:4,eying:3016:4,guncool:3020:4,abuse:3024:5
		gang06=chat:2969:5,dodge:2974:4,carjacked:2978:2,carjacking:2980:2,fight:2982:4,eying:2986:4,guncool:2990:4,abuse:2994:5|chat:2999:5,dodge:3004:4,carjacked:3008:2,carjacking:3010:2,fight:3012:4,eying:3016:4,guncool:3020:4,abuse:3024:5
		gang07=abuse:2566:6,chat:2572:5,dodge:2577:4,fight:2581:5,carjacked:2586:2,carjacking:2588:2|abuse:2590:6,chat:2596:5,dodge:2601:4,fight:2605:5,carjacked:2610:2,carjacking:2612:2
		gang08=abuse:2566:6,chat:2572:5,dodge:2577:4,fight:2581:5,carjacked:2586:2,carjacking:2588:2|abuse:2590:6,chat:2596:5,dodge:2601:4,fight:2605:5,carjacked:2610:2,carjacking:2612:2
		gang09=abuse:1680:6,chat:1686:8,dodge:1694:5,eying:1699:2,fight:1701:6,guncool:1707:1,carjacked:1708:1,carjacking:1709:2|abuse:1711:6,chat:1717:8,dodge:1725:5,eying:1730:2,fight:1732:6,guncool:1738:1,carjacked:1739:1,carjacking:1740:2
		gang10=abuse:1680:6,chat:1686:8,dodge:1694:5,eying:1699:2,fight:1701:6,guncool:1707:1,carjacked:1708:1,carjacking:1709:2|abuse:1711:6,chat:1717:8,dodge:1725:5,eying:1730:2,fight:1732:6,guncool:1738:1,carjacked:1739:1,carjacking:1740:2
		gang11=abuse:2167:6,chat:2173:5,dodge:2178:5,eying:2183:2,fight:2185:5,carjacked:2190:2,carjacking:2192:2|abuse:2194:6,chat:2200:5,dodge:2205:5,eying:2210:2,fight:2212:5,carjacked:2217:2,carjacking:2219:2
		gang12=abuse:2167:6,chat:2173:5,dodge:2178:5,eying:2183:2,fight:2185:5,carjacked:2190:2,carjacking:2192:2|abuse:2194:6,chat:2200:5,dodge:2205:5,eying:2210:2,fight:2212:5,carjacked:2217:2,carjacking:2219:2
		gang13=abuse:1610:7,chat:1617:6,dodge:1623:5,eying:1628:2,fight:1630:6,guncool:1636:5,carjacked:1641:2,carjacking:1643:2|abuse:1645:7,chat:1652:6,dodge:1658:5,eying:1663:2,fight:1665:6,guncool:1671:5,carjacked:1676:2,carjacking:1678:2
		gang14=abuse:1610:7,chat:1617:6,dodge:1623:5,eying:1628:2,fight:1630:6,guncool:1636:5,carjacked:1641:2,carjacking:1643:2|abuse:1645:7,chat:1652:6,dodge:1658:5,eying:1663:2,fight:1665:6,guncool:1671:5,carjacked:1676:2,carjacking:1678:2
		hos_man=abuse:1419:5,chat:1424:5,dodge:1429:4,fight:1433:4,gunpanic:1437:4
		hos_wom=abuse:1441:6,chat:1447:6,dodge:1453:5
		li_man1=abuse:2382:7,chat:2389:6,dodge:2395:5,fight:2400:5,gunpanic:2405:3,carjacked:2408:2,mugged:2410:2|abuse:2412:7,chat:2419:6,dodge:2425:5,fight:2430:5,gunpanic:2435:3,carjacked:2438:2,mugged:2440:2
		li_man2=abuse:2382:7,chat:2389:6,dodge:2395:5,fight:2400:5,gunpanic:2405:3,carjacked:2408:2,mugged:2410:2|abuse:2412:7,chat:2419:6,dodge:2425:5,fight:2430:5,gunpanic:2435:3,carjacked:2438:2,mugged:2440:2
		li_wom1=chat:2813:7,dodge:2820:6,carjacked:2826:2,mugged:2828:2,abuse:2830:7,shocked:2837:4
		li_wom2=chat:2786:6,dodge:2792:7,carjacked:2799:2,mugged:2801:2,abuse:2803:6,shocked:2809:4
		male01=abuse:778:12,chat:790:25,dodge:815:9,eying:824:8,gunpanic:832:7,carjacked:839:7,run:846:5,shocked:851:10
		male02=abuse:1528:7,chat:1535:7,dodge:1542:4,eying:1546:5,fight:1551:4,carjacked:1555:3,mugged:1558:4
		male03=abuse:1994:7,chat:2001:6,dodge:2007:5,eying:2012:3,fight:2015:6,guncool:2021:3,carjacked:2024:2,mugged:2026:2|abuse:2028:7,chat:2035:6,dodge:2041:5,eying:2046:3,fight:2049:6,guncool:2055:3,carjacked:2058:2,mugged:2060:2
		man=death:2841:8,fire:2849:8,grunt:2857:15,panic:2872:6
		medic=gunpanic:920:5,carjacked:925:5,run:930:6,getout:936:9,victim:945:12|gunpanic:957:5,carjacked:962:5,run:967:6,getout:973:9,victim:982:12
		mod_man=abuse:1133:6,chat:1139:6,dodge:1145:6,eying:1151:3,fight:1154:5,carjacked:1159:2,mugged:1161:2
		mod_wom=abuse:1102:7,chat:1109:8,dodge:1117:4,gunpanic:1121:4,mugged:1125:3,shocked:1128:5
		p_man1=abuse:1994:7,chat:2001:6,dodge:2007:5,eying:2012:3,fight:2015:6,guncool:2021:3,carjacked:2024:2,mugged:2026:2|abuse:2028:7,chat:2035:6,dodge:2041:5,eying:2046:3,fight:2049:6,guncool:2055:3,carjacked:2058:2,mugged:2060:2
		p_man2=abuse:1994:7,chat:2001:6,dodge:2007:5,eying:2012:3,fight:2015:6,guncool:2021:3,carjacked:2024:2,mugged:2026:2|abuse:2028:7,chat:2035:6,dodge:2041:5,eying:2046:3,fight:2049:6,guncool:2055:3,carjacked:2058:2,mugged:2060:2
		p_wom1=abuse:680:7,chat:687:10,dodge:697:10,carjacked:707:6,mugged:713:2,run:715:6,shocked:721:2
		p_wom2=abuse:1273:6,chat:1279:7,dodge:1286:5,gunpanic:1291:4,carjacked:1295:1,mugged:1296:2,shocked:1298:5
		pimp=abuse:728:5,chat:733:17,dodge:750:6,fight:756:9,guncool:765:7,carjacked:772:4,shocked:776:2
		prostitute=chat:2680:4,dodge:2684:3,mugged:2687:1,abuse:2688:4,fight:2692:4,solicit:2696:8,guncool:2704:4|chat:2708:4,dodge:2712:3,mugged:2715:1,abuse:2716:4,fight:2720:4,solicit:2724:8,guncool:2732:4
		prostitute2=chat:2736:4,dodge:2740:3,mugged:2743:2,abuse:2745:4,fight:2749:4,solicit:2753:8|chat:2761:4,dodge:2765:3,mugged:2768:2,abuse:2770:4,fight:2774:4,solicit:2778:8
		scum_man=abuse:1193:6,chat:1199:9,dodge:1208:5,eying:1213:5,fight:1218:10,gunpanic:1228:5,lost:1233:3,mugged:1236:1
		scum_wom=abuse:1237:5,chat:1242:13,dodge:1255:8,fight:1263:4,gunpanic:1267:4,mugged:1271:2
		shopper1=abuse:2083:7,chat:2090:7,dodge:2097:6,carjacked:2103:2,mugged:2105:2,shocked:2107:4
		shopper2=abuse:2111:7,chat:2118:7,dodge:2125:6,carjacked:2131:2,mugged:2133:2,shocked:2135:4
		shopper3=abuse:2139:7,chat:2146:7,dodge:2153:6,carjacked:2159:2,mugged:2161:2,shocked:2163:4
		st_man=abuse:1808:5,chat:1813:4,dodge:1817:3,fight:1820:4,gunpanic:1824:3
		st_wom=abuse:1827:5,chat:1832:5,dodge:1837:5,gunpanic:1842:3|abuse:1845:5,chat:1850:5,dodge:1855:5,gunpanic:1860:3
		stud_man=abuse:1562:4,chat:1566:5,dodge:1571:4,fight:1575:4,gunpanic:1579:2,mugged:1581:2,shocked:1583:3
		stud_wom=abuse:1586:4,chat:1590:4,dodge:1594:4,fight:1598:4,gunpanic:1602:4,mugged:1606:2,shocked:1608:2
		swat=chase:524:6|chase:530:6|chase:536:6|chase:542:6
		taxi_d=abuse:2642:6,carjacked:2648:7|abuse:2655:6,carjacked:2661:7
		woman=death:2271:10,fire:2281:9,grunt:2290:11,panic:2301:8
		worker1=abuse:1784:6,chat:1790:6,dodge:1796:4,eying:1800:2,fight:1802:3,gunpanic:1805:3
		worker2=abuse:2062:4,chat:2066:4,dodge:2070:3,eying:2073:3,fight:2076:3,gunpanic:2079:4
		""";

	static Dictionary<string, Dictionary<string, (int First, int Count)>[]> voices;

	/// Everyone talking at once is a din: this many voices at a time.
	const int MostAtOnce = 5;
	static readonly List<SoundHandle> talking = new();

	static Dictionary<string, Dictionary<string, (int, int)>[]> Read()
	{
		var result = new Dictionary<string, Dictionary<string, (int, int)>[]>();
		foreach ( var raw in Table.Split( '\n' ) )
		{
			var line = raw.Trim().Split( '=' );
			if ( line.Length < 2 ) continue;
			var people = line[1].Split( '|' );
			var list = new Dictionary<string, (int, int)>[people.Length];
			for ( int i = 0; i < people.Length; i++ )
			{
				list[i] = new();
				foreach ( var entry in people[i].Split( ',' ) )
				{
					var f = entry.Split( ':' );
					list[i][f[0]] = (int.Parse( f[1] ), int.Parse( f[2] ));
				}
			}
			result[line[0]] = list;
		}
		return result;
	}

	/// What someone says for a reason (fight, chat ...), in their own voice or, failing that, any man's or woman's: a sample's name. Null if they've nothing to say.
	public static string Choose( PedDefinition who, int voice, string why )
	{
		voices ??= Read();
		(int First, int Count) take = default;
		if ( voices.TryGetValue( who.Name, out var own ) ) own[voice % own.Length].TryGetValue( why, out take );
		if ( take.Count == 0 && voices.TryGetValue( who.Woman ? "woman" : "man", out var any ) ) any[0].TryGetValue( why, out take );
		if ( take.Count == 0 ) return null;
		return SfxBank.NameOf( take.First + Random.Shared.Next( take.Count ) );
	}

	/// Says it, if there aren't too many talking already.
	public static SoundHandle Say( string words, Vector3 at, float range = 28f, bool urgent = false )
	{
		talking.RemoveAll( t => !t.IsValid() || !t.IsPlaying );
		if ( talking.Count >= MostAtOnce * (urgent ? 2 : 1) ) return null;
		var handle = Sfx.Play( words, at, 0.9f, 1f, range );
		if ( handle is not null ) talking.Add( handle );
		return handle;
	}
}
