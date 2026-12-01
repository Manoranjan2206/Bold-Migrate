# Box/Rectangle Style Conversion from RPT to RDL

## Objective

Enable the converter to preserve styling for Crystal Reports box objects when they are converted to RDL rectangles.

Today, the converter creates the rectangle item successfully, but it does not transfer the box styling such as:

- background color
- border color
- border line styles (single, double, dashed, dotted)
- suppression/visibility

This document is intended to be used as implementation input for the coding agent.

---

## Current Repository Findings

### 1. Rectangle conversion exists but is style-blind

The active rectangle builder is in:

- [src/reports/sections/itemModel/Rectangle.cs](../src/reports/sections/itemModel/Rectangle.cs)

Current behavior:

- creates an RDL rectangle
- sets Name, Top, Left, Height, Width
- creates an empty Style object
- creates an empty ReportItems collection

It does not read the Crystal `BoxObject.Border` information at all.

### 2. Style helpers already exist and are used by other item types

The repository already contains reusable styling logic in:

- [src/reports/sections/helper/StyleHelper.cs](../src/reports/sections/helper/StyleHelper.cs)

That helper already supports:

- border detection
- border style mapping
- color formatting
- border application to an RDL Style object

Other converters already use this helper successfully, for example:

- [src/reports/sections/itemModel/Textbox.cs](../src/reports/sections/itemModel/Textbox.cs)
- [src/reports/sections/itemModel/Image.cs](../src/reports/sections/itemModel/Image.cs)
- [src/reports/sections/itemModel/SubReport.cs](../src/reports/sections/itemModel/SubReport.cs)

### 3. Rectangle conversion is wired through the report item pipeline

The dispatcher is in:

- [src/reports/sections/ReportItemBuilder.cs](../src/reports/sections/ReportItemBuilder.cs)

That file sends `BoxObject` instances into the rectangle builder. No additional logic is needed there unless the agent wants to add explicit visibility handling or future properties.

### 4. There is also a legacy builder copy

There is another older implementation in:

- [src/builder/ReportItemBuilder.cs](../src/builder/ReportItemBuilder.cs)

This file contains a similar `BuildRectangle` method. If the project still uses that path in any build scenario, the same fix should be mirrored there to keep behavior consistent. However, the active conversion path in the current repository appears to be the newer one under the `reports/sections` namespace.

---

## Root Cause

The rectangle conversion class is currently only translating layout properties and not the visual formatting properties from the Crystal `BoxObject`.

In other words:

- position and size are converted
- style information is ignored

That is why a box appears in the output RDL but its shades, borders, and other formatting do not.

---

## Expected Behavior

When a Crystal Reports `BoxObject` is converted:

1. the RDL rectangle is created at the correct position and size
2. its style includes:
   - background color when the box has a fill color
   - borders when the box has visible line styles
3. the border format is mapped to RDL-compatible values
4. suppression/visibility is preserved if the object is hidden in Crystal

---

## Implementation Plan

### Step 1: Update the rectangle builder

Modify [src/reports/sections/itemModel/Rectangle.cs](../src/reports/sections/itemModel/Rectangle.cs) so that it:

- creates the rectangle as today
- builds a style from the box border/background data
- applies that style to the rectangle
- preserves suppression visibility if needed

### Step 2: Reuse the existing style helper

The implementation should reuse the existing helper methods in [src/reports/sections/helper/StyleHelper.cs](../src/reports/sections/helper/StyleHelper.cs), instead of introducing a separate border-mapping implementation.

The rectangle builder should follow the same approach already used by textboxes and images:

- check whether the border has any visible lines
- check whether the background color is present
- if either exists, create a `Style`
- apply background color with `StyleHelper.FormatColor(...)`
- apply borders with `StyleHelper.ApplyBorderStyle(...)`

### Step 3: Preserve suppression state

If the Crystal box object is suppressed, the corresponding RDL rectangle should receive:

```csharp
rect.Visibility = new RdlDOM.Visibility { Hidden = "true" };
```

### Step 4: Keep behavior consistent with other item types

The rectangle conversion should behave like the textbox and image builders:

- no style => no style object needed
- border-only => border styling only
- background-only => background only
- both => both

---

## Recommended Code Shape

The agent should implement the rectangle builder in a pattern similar to this:

```csharp
internal static RdlDOM.Rectangle BuildRectangle(BoxObject obj, ref int nameCounter)
{
    var rectangle = new RdlDOM.Rectangle
    {
        Name   = "Box_" + (++nameCounter),
        Top    = SectionHelper.FormatInches(obj.Top / SectionHelper.TwipsPerInch),
        Left   = SectionHelper.FormatInches(obj.Left / SectionHelper.TwipsPerInch),
        Height = SectionHelper.FormatInches(obj.Height / SectionHelper.TwipsPerInch),
        Width  = SectionHelper.FormatInches(obj.Width / SectionHelper.TwipsPerInch),
        ReportItems = new RdlDOM.ReportItems()
    };

    var style = BuildRectangleStyle(obj);
    if (style != null)
        rectangle.Style = style;

    if (obj.ObjectFormat.EnableSuppress)
        rectangle.Visibility = new RdlDOM.Visibility { Hidden = "true" };

    return rectangle;
}

private static RdlDOM.Style BuildRectangleStyle(BoxObject obj)
{
    var border = obj.Border;
    Color bg = border.BackgroundColor;
    bool hasBg = !bg.IsEmpty && bg != Color.Transparent;
    bool hasBorder = StyleHelper.HasAnyBorder(border);

    if (!hasBg && !hasBorder)
        return null;

    var style = new RdlDOM.Style();

    if (hasBg)
        style.BackgroundColor = StyleHelper.FormatColor(bg);

    if (hasBorder)
        StyleHelper.ApplyBorderStyle(style, border);

    return style;
}
```

---

## Important Notes for the Agent

### Use the existing helper, not a duplicate implementation

Do not re-create border mapping logic from scratch. The repository already has the right abstraction in [src/reports/sections/helper/StyleHelper.cs](../src/reports/sections/helper/StyleHelper.cs).

### Preserve existing layout behavior

Do not change:

- name generation pattern
- position calculation
- size calculation
- report item collection initialization

### Keep the change minimal and targeted

This task should only affect rectangle conversion behavior, not the general report structure or other item types.

### Consider the legacy builder too

If the agent finds that the old builder under [src/builder/ReportItemBuilder.cs](../src/builder/ReportItemBuilder.cs) is still relevant for any build path, make the same change there for parity.

---

## Acceptance Criteria

The implementation is considered complete when:

- a Crystal `BoxObject` converts to an RDL `<Rectangle>`
- the resulting rectangle carries visual styling when the source box has a background color or borders
- border styles are emitted as RDL-compatible values
- the conversion still preserves location and size
- the build succeeds without regressions

---

## Suggested Verification Steps

After implementing the change, verify it by:

1. building the converter project
2. opening a sample report containing a box object
3. checking the generated RDL for a rectangle with:
   - `<Style>`
   - `<BackgroundColor>` when a fill is present
   - `<LeftBorder>`, `<RightBorder>`, `<TopBorder>`, `<BottomBorder>` when border lines are present

### Build command

From the repository root, the agent can verify with:

```powershell
dotnet msbuild src/CrystalReportToSSRSConverterEngine.csproj -property:Configuration=Debug
```

---

## Sample Expected RDL Output

When a box has a background color and borders, the resulting rectangle should resemble:

```xml
<Rectangle Name="Box_1">
  <Top>0.500in</Top>
  <Left>0.250in</Left>
  <Height>1.000in</Height>
  <Width>2.000in</Width>
  <Style>
    <BackgroundColor>#FF0000</BackgroundColor>
    <Border>
      <Style>Solid</Style>
    </Border>
    <TopBorder>
      <Color>#000000</Color>
      <Style>Solid</Style>
      <Width>1pt</Width>
    </TopBorder>
    <BottomBorder>
      <Color>#000000</Color>
      <Style>Solid</Style>
      <Width>1pt</Width>
    </BottomBorder>
    <LeftBorder>
      <Color>#000000</Color>
      <Style>Solid</Style>
      <Width>1pt</Width>
    </LeftBorder>
    <RightBorder>
      <Color>#000000</Color>
      <Style>Solid</Style>
      <Width>1pt</Width>
    </RightBorder>
  </Style>
</Rectangle>
```

---

## Short Agent Prompt

If a coding agent is being used directly, the following prompt can be used:

"Implement support for styling on Crystal Reports box objects during RPT to RDL conversion. In the active converter path under src/reports/sections/itemModel/Rectangle.cs, update the rectangle builder to apply background color and border styles from BoxObject.Border using the existing StyleHelper logic. Preserve location/size/name behavior and handle suppression visibility. Keep the change minimal and verify by building the project."
