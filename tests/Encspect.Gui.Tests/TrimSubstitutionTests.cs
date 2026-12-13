using System.Collections;
using System.Reflection;
using System.Xml.Linq;
using Avalonia.Controls;

namespace Encspect.Gui.Tests;

// The GUI's NativeAOT publish has no trim or AOT warning because ILLink.Substitutions.xml leaves out the body of the one TreeDataGrid method
// that the compiler warns about (docs/development.md, "The GUI"). A TreeDataGrid release that renames or reshapes the method would leave the
// file naming nothing, and the warning would come back only in the publish; this test says so at once, and so does CI's publish.
public class TrimSubstitutionTests
{
    private static readonly string Root = Path.GetFullPath(Path.Combine(Fixtures.Directory, "..", ".."));

    [Fact]
    public void The_substituted_method_is_still_a_method_of_the_grid()
    {
        XElement method = Method();
        Assert.Equal("remove", (string?)method.Attribute("body"));

        string signature = (string)method.Attribute("signature")!;
        MethodInfo? found = typeof(TreeDataGrid).GetMethod("TryGetItemType", BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, [typeof(IEnumerable)]);
        Assert.NotNull(found);
        Assert.Equal($"{found.ReturnType.FullName} {found.Name}({string.Join(",", found.GetParameters().Select(p => p.ParameterType.FullName))})", signature);
    }

    [Fact]
    public void The_substitution_names_the_assembly_and_type_of_the_grid_and_the_publish_reads_the_file()
    {
        XElement type = Method().Parent!;
        XElement assembly = type.Parent!;
        Assert.Equal(typeof(TreeDataGrid).Assembly.GetName().Name, (string?)assembly.Attribute("fullname"));
        Assert.Equal(typeof(TreeDataGrid).FullName, (string?)type.Attribute("fullname"));

        string project = File.ReadAllText(Path.Combine(Root, "src", "Encspect.Gui", "Encspect.Gui.csproj"));
        Assert.Contains("<IlcArg Include=\"--substitution:$(MSBuildProjectDirectory)/ILLink.Substitutions.xml\" />", project, StringComparison.Ordinal);
        Assert.Contains("<TrimmerSingleWarn>false</TrimmerSingleWarn>", project, StringComparison.Ordinal);
    }

    // It is the only substitution: a second one would need its own reason in the documentation.
    [Fact]
    public void It_is_the_only_method_substituted()
    {
        Assert.Single(Document().Descendants("method"));
        Assert.Single(Document().Descendants("type"));
        Assert.Single(Document().Descendants("assembly"));
    }

    private static XDocument Document() => XDocument.Load(Path.Combine(Root, "src", "Encspect.Gui", "ILLink.Substitutions.xml"));

    private static XElement Method() => Document().Descendants("method").Single();
}
