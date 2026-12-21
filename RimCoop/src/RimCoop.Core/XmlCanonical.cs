using System;
using System.Linq;
using System.Xml.Linq;

namespace RimCoop.Core {
/// <summary>Settings XML in a fixed form (children sorted by name at every depth, attributes kept, no formatting), so equal settings give equal text.</summary>
public static class XmlCanonical {
 public static string Text(XElement el) => Copy(el).ToString(SaveOptions.DisableFormatting);

 static XElement Copy(XElement el) {
  var copy = new XElement(el.Name, el.Attributes());
  if (!el.HasElements) { copy.Value = el.Value.Trim(); return copy; }
  foreach (var child in el.Elements().OrderBy(c => c.Name.LocalName, StringComparer.Ordinal)) copy.Add(Copy(child));
  return copy;
 }
}
}
