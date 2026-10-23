using WEN.Audio.Contracts;

namespace Unit;

/// <summary>Asset ID 语义：路径无关、移动/重命名不变、UUIDv7 时间有序。</summary>
public class AssetIdTests
{
    [Fact]
    public void New_IsUuidV7_AndUnique()
    {
        var a = AssetId.New();
        var b = AssetId.New();

        Assert.NotEqual(a, b);
        Assert.Equal(7, a.Value[14] - '0'); // version nibble = 7
    }

    [Fact]
    public void Parse_RoundTrips()
    {
        var id = AssetId.New();
        var parsed = AssetId.Parse(id.Value);
        Assert.Equal(id, parsed);
        Assert.Equal(id.ToPrefixedString(), $"asset:{id.Value}");
    }

    [Fact]
    public void Parse_AcceptsPrefixedForm()
    {
        var id = AssetId.New();
        Assert.True(AssetId.TryParse($"asset:{id.Value}", out var parsed));
        Assert.Equal(id, parsed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public void Parse_RejectsInvalid(string? value)
    {
        Assert.False(AssetId.TryParse(value, out _));
    }

    [Fact]
    public void New_Ids_AreTimeOrdered()
    {
        var first = AssetId.New();
        Thread.Sleep(5);
        var second = AssetId.New();
        Assert.True(string.CompareOrdinal(first.Value, second.Value) < 0);
    }
}

public class ContentIdTests
{
    [Fact]
    public void FromHash_NormalizesAndPrefixes()
    {
        var hash = new string('A', 64);
        var id = ContentId.FromHash(hash);
        Assert.Equal(new string('a', 64), id.Value);
        Assert.Equal($"sha256:{new string('a', 64)}", id.ToPrefixedString());
    }

    [Fact]
    public void SameContent_SameHash()
    {
        var a = ContentId.FromHash(new string('b', 64));
        var b = ContentId.FromHash(new string('b', 64));
        Assert.Equal(a, b);
    }

    [Fact]
    public void FromHash_RejectsBadInput()
    {
        Assert.Throws<FormatException>(() => ContentId.FromHash("xyz"));
        Assert.Throws<FormatException>(() => ContentId.FromHash(new string('a', 63)));
    }

    [Fact]
    public void Parse_AcceptsWithAndWithoutScheme()
    {
        var hex = new string('c', 64);
        Assert.Equal(ContentId.FromHash(hex), ContentId.Parse($"sha256:{hex}"));
        Assert.Equal(ContentId.FromHash(hex), ContentId.Parse(hex));
    }
}

public class ContentIdentityTests
{
    [Fact]
    public void Computed_HasContentId()
    {
        var identity = ContentIdentity.Computed(new string('d', 64));
        Assert.Equal(HashStatus.Computed, identity.Status);
        Assert.Equal($"sha256:{new string('d', 64)}", identity.ContentId);
    }

    [Fact]
    public void Pending_HasNoContentId()
    {
        var identity = ContentIdentity.Pending();
        Assert.Equal(HashStatus.Pending, identity.Status);
        Assert.Null(identity.ContentId);
    }
}
