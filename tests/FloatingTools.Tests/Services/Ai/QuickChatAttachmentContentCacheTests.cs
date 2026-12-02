using FloatingTools.App.Services.Ai;

namespace FloatingTools.Tests.Services.Ai;

public sealed class QuickChatAttachmentContentCacheTests
{
    [Fact]
    public void TryGetBase64_MissesUntilSet()
    {
        var cache = new QuickChatAttachmentContentCache();

        Assert.False(cache.TryGetBase64("a.png", out _));

        cache.SetBase64("a.png", "AAAA");

        Assert.True(cache.TryGetBase64("a.png", out var base64));
        Assert.Equal("AAAA", base64);
    }

    [Fact]
    public void Remove_ClearsOnlyTheNamedEntry()
    {
        var cache = new QuickChatAttachmentContentCache();
        cache.SetBase64("a.png", "AAAA");
        cache.SetBase64("b.png", "BBBB");

        cache.Remove("a.png");

        Assert.False(cache.TryGetBase64("a.png", out _));
        Assert.True(cache.TryGetBase64("b.png", out _));
    }

    [Fact]
    public void Clear_RemovesEveryEntry()
    {
        var cache = new QuickChatAttachmentContentCache();
        cache.SetBase64("a.png", "AAAA");
        cache.SetBase64("b.png", "BBBB");

        cache.Clear();

        Assert.False(cache.TryGetBase64("a.png", out _));
        Assert.False(cache.TryGetBase64("b.png", out _));
    }

    [Fact]
    public void AssetFileNameLookup_IsCaseInsensitive()
    {
        var cache = new QuickChatAttachmentContentCache();
        cache.SetBase64("Asset.PNG", "AAAA");

        Assert.True(cache.TryGetBase64("asset.png", out var base64));
        Assert.Equal("AAAA", base64);
    }

    [Fact]
    public void TheCacheIsBounded_TheLeastRecentlyUsedImageLeavesFirst()
    {
        var cache = new QuickChatAttachmentContentCache();
        for (var index = 0; index < QuickChatAttachmentContentCache.Capacity; index++)
            cache.SetBase64($"{index}.png", "AAAA");

        Assert.True(cache.TryGetBase64("0.png", out _));
        cache.SetBase64("new.png", "BBBB");

        Assert.Equal(QuickChatAttachmentContentCache.Capacity, cache.Count);
        Assert.True(cache.TryGetBase64("0.png", out _));
        Assert.False(cache.TryGetBase64("1.png", out _));
    }
}
