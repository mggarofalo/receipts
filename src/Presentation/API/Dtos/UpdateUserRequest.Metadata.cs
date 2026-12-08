using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;

namespace API.Generated.Dtos;

// The spec makes `role` optional, but the generator types it as a non-nullable string, which ASP.NET
// treats as implicitly required. Skipping model validation for it lets a PUT omit it to leave roles
// alone; UpdateUserRequestValidator still checks a role that is sent.
[ModelMetadataType(typeof(UpdateUserRequestMetadata))]
public partial class UpdateUserRequest;

internal sealed class UpdateUserRequestMetadata
{
	[ValidateNever]
	public string? Role { get; set; }
}
