using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>
///     A static class for accessing resources used by this package.
/// </summary>
public static class StyleSheetUtility
{
    /// <summary> USS class name of the items in the list. </summary>
    public const string GuidComponentValueUssClassName = "guid-component__guid-value";

    private static StyleSheet _guidComponentStyle;

    /// <summary> StyleSheet for <see cref="GuidComponent" /> </summary>
    public static StyleSheet GuidComponentStyle
    {
        get
        {
            if (!_guidComponentStyle)
            {
                _guidComponentStyle = GetAsset<StyleSheet>("Editor/GuidComponent.uss");
            }

            return _guidComponentStyle;
        }
    }

    private static T GetAsset<T>(string relativePath) where T : Object
    {
        string[] results =
            AssetDatabase.FindAssets($"a:packages t:StyleSheet glob:{relativePath}");
        if (results.Length == 0)
        {
            Debug.LogError(
                $"Cannot find {relativePath}! Make sure the package is installed as a package in the \"Packages\" folder!");
            return null;
        }

        GUID.TryParse(results[0], out GUID guid);
        return AssetDatabase.LoadAssetByGUID<T>(guid);
    }
}
