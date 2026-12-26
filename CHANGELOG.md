# Changelog

## [3.0.0] - Unreleased

This version is a rewrite. Cross scene references from 2.x aren't converted, so they have to be assigned again.

### Added
- Assign any GameObject or component in a saved scene to a reference, without adding a `GuidComponent` to it first.
- Assigning a reference doesn't change the scene of its target, so that scene can be locked by someone else.
- References keep working when their target is moved to another scene or becomes part of a prefab.
- A warning when you delete objects that cross scene references still use, with a button to undo the deletion.
- Project Auditor lists the references whose target no longer exists. This needs Unity's `com.unity.project-auditor-rules` package.
- `GuidManager.Register` and `GuidManager.Unregister` for objects that are created at runtime, and `GuidManager.TryGetGuid`.
- **Tools > Cross Scene References > Remove All Registries...** removes the package's data from all scenes. Use it before you uninstall the package.

### Changed
- Unity 6000.7 or newer is required.
- All types are now in the `EmreeDev.UnityGuidReference` namespace, and `GuidManager` uses `UnityEngine.GUID` instead of `System.Guid`.
- Each scene has at most one hidden `GuidRegistry` object, which replaces the components on the referenced objects.
- Copying a scene clears the copy's references to its own objects, so that they never point to the original scene.

### Removed
- `GuidComponent`. Objects that had one now have a missing script, which you can remove.
- `SerializableGuid`, `GuidMappings`, and the debug windows.
- The support for Component Names.

### Fixed
- The sample loads its second scene without any changes to the build settings.
