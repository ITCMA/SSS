using Sss.Web.Models;
using Sss.Web.Services;

namespace Sss.Tests;

public class HdxDrivesTests
{
    [Fact]
    public void One_network_drive_reported_from_several_places_is_listed_once()
    {
        var drives = HdxDrives.Parse(
        [
            @"g: -> \\files.demo.local\share\Team (profile)",
            @"u: -> \\files.demo.local\home\demo.user (profile)",
            @"\\files.demo.local\share\Team (mounted by the user, profile)",
            @"\\FILES.demo.local\home\demo.user (profile)",
            @"G: -> \\files.demo.local\share\Team",
        ]);
        Assert.Equal([new HdxDrive("G:", @"\\files.demo.local\share\Team", "network", false), new HdxDrive("U:", @"\\files.demo.local\home\demo.user", "network", true)], drives);
    }

    [Fact]
    public void Drives_of_the_endpoint_are_told_apart_also_without_a_letter()
    {
        var drives = HdxDrives.Parse([@"\\client\C$ (profile)", @"V: -> \\Client\C$", @"\\Client\H$ (profile)", @"R: -> \\srv1\data"]);
        Assert.Equal([new HdxDrive("R:", @"\\srv1\data", "network", false), new HdxDrive("V:", @"\\Client\C$", "client", false), new HdxDrive(null, @"\\Client\H$", "client", true)], drives);
    }

    [Fact]
    public void Drives_of_the_endpoint_reported_by_Citrix_are_listed_with_label_and_type()
    {
        var drives = HdxDrives.Parse(
        [
            "client|C:|Fixed|Local Disk (C: on DEMO-PC)", "client|H:|Removable|", @"V: -> \\Client\C$", @"\\client\H$ (profile)",
            "client|C:|Fixed|Local Disk (C: on DEMO-PC)", "client|D:|Something new|Data",
        ]);
        Assert.Equal(
        [
            new HdxDrive("V:", "Local Disk (C: on DEMO-PC)", "client", false, "fixed"),
            new HdxDrive(null, "Data", "client", false),
            new HdxDrive(null, "H:", "client", false, "removable"),
        ], drives);
    }

    [Fact]
    public void The_session_wins_over_an_old_mapping_of_the_same_letter()
    {
        var d = Assert.Single(HdxDrives.Parse([@"X: -> \\old\share (profile)", @"X: -> \\new\share"]));
        Assert.Equal(@"\\new\share", d.Path);
    }

    [Fact]
    public void Folders_with_spaces_and_brackets_stay_whole_and_unreadable_lines_are_dropped()
    {
        var d = Assert.Single(HdxDrives.Parse([@"P: -> \\srv\Projects (2026)\Big Files", "nonsense", ""]));
        Assert.Equal(@"\\srv\Projects (2026)\Big Files", d.Path);
    }
}
