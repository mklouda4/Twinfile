using System;
using Avalonia.Data;
using Avalonia.Markup.Xaml;
using Twinfile.Core.Localization;

namespace Twinfile.App.Services;

public sealed class TExtension(string text) : MarkupExtension
{
	public override object ProvideValue(IServiceProvider serviceProvider)
	{
		return new ReflectionBinding("Value")
		{
			Source = L.Bind(text),
			Mode = BindingMode.OneWay
		};
	}
}
