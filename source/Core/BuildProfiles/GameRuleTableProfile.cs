using System.Collections.Immutable;

namespace San14Tenkazu;

internal sealed class GameRuleTableProfile
{
    internal static bool Includes(GameFeature feature) => feature is GameFeature.RuleTables or GameFeature.Tactics
        or GameFeature.Policies or GameFeature.Offices or GameFeature.Ranks or GameFeature.Doctrines;

    // Original code from the 1.0.2.0 image. Rule tables share the same world object, but the
    // native entry points and codecs were traced and replayed independently of the old profile.
    private static readonly ImmutableArray<GameDataGuard> Formation =
    [
        new(0x2B24D0, 128, "DF828953D8C8EF5F5F40E9C30819C48D92C876F727416D56303F3ECA6B814709"),
        new(0x2B4AA0, 132, "E0BAF8B849023848AC075ED248E5C6029A6FBEEDA78F7730FBF50FB7081667EA"),
        new(0x2B4A10, 132, "6DF4E19991A9D127255EB8EB8706FF46F00EBFA72A6D824FC832E3DA2C7548DA"),
        new(0x2AC010, 132, "41CBCC6849C70E5C78887CD1F28D6D47184DEFE103BA161EE1F1A961E89304D9"),
        new(0x2B4B30, 132, "78E46B0366FD0A27A80681833121BE922EC6BF1A136FB8573EDD1447B3FCECDF"),
    ];
    private static readonly ImmutableArray<GameDataGuard> Tactic =
    [
        new(0x170BE0, 164, "36272B2577598C17536C48FFBE56F6B277A83CC8C80B7CCB6A643C58A1894F28"),
        new(0x16E4C0, 137, "654162EE7CDB9BC1C78FF3D06736FF31A53E16754148C0AD3E7608FCE420B96C"),
        new(0x16E550, 137, "272C496E04C974D084BD651A25546E94E10F874900B6347421CC1B05DCC9FAC1"),
        new(0x16E5E0, 137, "CAF257C644A9FB2F3EBBC57576E17C13EFB2C74FCCBBE2F5802FCF0C93327664"),
        new(0x16E670, 137, "FB3B422D94EB84848BF2F5C470C769CBF97802AD74B6545741518F713B069316"),
        new(0x16DD50, 94, "7C3F28D03169A9850587A13D757CB13A1AC708D14DB2894330538EA570FD03DF"),
        new(0x22FB30, 42, "010E488716B8D98F62C37BE92CDF92F43FAE419958505DC25B85C1E945AB3B98"),
        new(0x235EA0, 49, "0BB71802AD5EF39A9B1855468BE816E2965FD9A9CBC11825DDFC9B0EDC44EF7E"),
        new(0x241530, 2926, "AA4FE570D05BEF66484CD230FA2FC0CE2DF7BBA978AE08B16711E45DDD639600"),
    ];
    private static readonly ImmutableArray<GameDataGuard> Policy =
    [
        new(0x22DFD0, 152, "537AA286E7B7922F2D69FBC59748D76E83222FA2DFB0C0CFC42E77B7B54ED7E9"),
        new(0x235C60, 52, "A7C1734BB9045F16EB45E6CADC15F9D4FB9905E4C7955D005A8ADE7B3423D45B"),
        new(0x235CA0, 49, "8B7188F1A8ECACBE8888D4B8D67D0E6A5666E3BBDA5B6A7FF94B3DBA45A8C507"),
        new(0x25A730, 332, "7001B570ECB6D9CAB9597F8B407126A796E21E5E2D879944127412B6EDDA84BC"),
        new(0x240A00, 288, "9D8A43F350CF78736D4D8C5214118CD956B5C8B8B1271E44FFB8083AE9FEC2FB"),
        new(0x240B20, 505, "EC72BC9CCB86AD27667795D0D0040431EEA6C0230FE4D1322E22CAB9096E1720"),
    ];
    private static readonly ImmutableArray<GameDataGuard> Office =
    [
        new(0x93590, 96, "3A1DA9147DF5C15EF805A5A002133B14D400BFC99D1DA5612996DD3AEDB5A399"),
        new(0x1EF620, 123, "7B3B73AEF5A241F10A4FD290BA1BE2255F650F923A467EC71178323A98BFD95A"),
        new(0x22FA10, 42, "81DEDDBB75386F2A5A1AC3342E90A44F915A615582FE906F333EE5BF918698B6"),
        new(0x235CE0, 58, "7F5195FC5FC9D1ED5935BD2AD25F24C8A3B7734DF2AA02C450CE60E4334CBCB6"),
        new(0x258020, 212, "7C3CBC6E86C248857898D49222187A3305939F8069584E4E54565A7E2EE68126"),
        new(0x240D20, 1024, "1401A0EC08B0F7C7D789D5D50F47586D44495CDE0D3A67F2F4E521D43863A22F"),
    ];
    private static readonly ImmutableArray<GameDataGuard> Rank =
    [
        new(0x2B4D06, 8, "9F678D4A933830176265B86EFCAD035E8355DCC972D6AD0A2DE33B68D3E6DA20"),
        new(0x1DFAD4, 7, "2C8922797243FBF0223812DD53191C29366D64DFBBD6A737400961C8F7C2472B"),
        new(0x231937, 9, "4A77231C254BBD9F57E17603545298B586721DEBCC3D4EFC4DDCBF312DC6D461"),
    ];
    private static readonly ImmutableArray<GameDataGuard> Doctrine =
    [
        new(0x22DB30, 105, "F20C96DE156E1CAD6F4AFE001F18C85E1BC509ED14E6BB03B39C2E56BF8E4383"),
        new(0x324E00, 283, "50777A83928B1886679D0BF992B8ED73E9B40786F3A2663DDD321498E6655AB4"),
        new(0x22C5D0, 17, "C57980619FCA68068D07532829A1C902EE742E2F32E901755CC742BA15962ED3"),
    ];
    private static readonly ImmutableArray<GameDataGuard> Codec =
    [
        new(0xDAC0, 36, "CF1853AFE8C3F433277BE409E33473AB820BB0E6896214C44850E40CB4F68906"),
        new(0xDA60, 34, "61C316E39D64CB3BC6D58AC9FFADA4F564CA734076D43FE9FCA140098EEC8001"),
        new(0xDAF0, 36, "7D73B0C46F74D20583B46DF728615FA4EEAE503BC399E6BD13FEC656FB97102E"),
        new(0xDA90, 34, "4ECCCFD1DEE78E6546735A23364FA9638E4B6EB584C0EB48611FF0351A164001"),
    ];

    private readonly ImmutableDictionary<GameFeature, ImmutableArray<GameDataGuard>> tables;
    internal bool IsDefaultOrEmpty => tables.IsEmpty;
    internal bool Supports(GameFeature feature) => tables.ContainsKey(feature);
    private GameRuleTableProfile(Dictionary<GameFeature, ImmutableArray<GameDataGuard>> entries)
    {
        tables = entries.ToImmutableDictionary(e => e.Key, e => e.Value.AddRange(Codec));
    }

    private GameRuleTableProfile(ImmutableDictionary<GameFeature, ImmutableArray<GameDataGuard>> selected) => tables = selected;

    internal GameRuleTableProfile Select(Func<GameFeature, bool> include) =>
        new(tables.Where(pair => include(pair.Key)).ToImmutableDictionary());

    internal static readonly GameRuleTableProfile Empty = new(new Dictionary<GameFeature, ImmutableArray<GameDataGuard>>());
    internal static readonly GameRuleTableProfile NovemberGuards = new(new Dictionary<GameFeature, ImmutableArray<GameDataGuard>>()
    {
        [GameFeature.RuleTables] = Formation, [GameFeature.Tactics] = Tactic,
        [GameFeature.Policies] = Policy, [GameFeature.Offices] = Office,
        [GameFeature.Ranks] = Rank, [GameFeature.Doctrines] = Doctrine
    });

    internal IEnumerable<GameDataGuard> Required(GameFeature? feature)
    {
        if (feature is { } table && tables.TryGetValue(table, out var guards)) return guards;
        // The developer round-trip explicitly exercises every table.
        if (feature is null && !tables.IsEmpty) return tables.Values.SelectMany(g => g).Distinct();
        throw new InvalidDataException(L.Rules.Incompatible);
    }
}
