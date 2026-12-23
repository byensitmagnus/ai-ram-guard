using AiRamGuard.Core;
using Xunit;

public class PageFileTests
{
    const long GB = 1L << 30;

    static long Max(string setting, long ramGB = 16, long nowGB = 3, long sizeGB = 480, long freeGB = 300) =>
        PageFile.MaxBytes([setting], ["C:"], ramGB * GB, nowGB * GB, d => d == "C:" ? (sizeGB * GB, freeGB * GB) : null) / GB;

    [Fact]
    public void A_system_managed_file_grows_to_three_times_the_RAM_within_an_eighth_of_the_drive_and_what_is_free()
    {
        Assert.Equal(48, Max(@"?:\pagefile.sys"));
        Assert.Equal(48, Max(@"C:\pagefile.sys 0 0"));
        Assert.Equal(30, Max(@"?:\pagefile.sys", sizeGB: 240));
        Assert.Equal(13, Max(@"?:\pagefile.sys", freeGB: 10));
        Assert.Equal(4, Max(@"?:\pagefile.sys", ramGB: 1));
    }

    [Fact]
    public void A_fixed_size_no_pagefile_and_an_unreadable_setting()
    {
        Assert.Equal(4, Max(@"C:\pagefile.sys 2048 4096"));
        Assert.Equal(0, Max(""));
        Assert.Equal(0, Max(@"Z:\pagefile.sys 0 0")); // a drive we can't read: unknown, not "no limit"
        Assert.Equal(0, Max("nonsense"));
    }

    [Fact]
    public void This_PCs_own_setting_can_be_read() => Assert.True(PageFile.MaxCommitBytes(16 * GB, 18 * GB) >= 0);
}
