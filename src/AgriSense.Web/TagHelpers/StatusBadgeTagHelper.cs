using Microsoft.AspNetCore.Razor.TagHelpers;
namespace AgriSense.Web.TagHelpers;
/// <summary>Custom Tag Helper: &lt;status-badge status="Approved"&gt;&lt;/status-badge&gt;</summary>
[HtmlTargetElement("status-badge")]
public class StatusBadgeTagHelper : TagHelper {
  public string Status { get; set; }
  public override void Process(TagHelperContext context, TagHelperOutput output) {
    output.TagName = "span";
    var c = Status == "Approved" ? "success" : Status == "Rejected" ? "danger" : "warning";
    output.Attributes.SetAttribute("class", $"badge text-bg-{c}");
    output.Content.SetContent(Status);
  }
}
