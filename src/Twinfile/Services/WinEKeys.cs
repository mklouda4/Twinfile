namespace Twinfile.App.Services;

/// <summary>Rozhoduje, co s klávesou E. Bez volání Windows, aby šlo testovat.</summary>
public sealed class WinEKeys
{
	public enum Result
	{
		/// <summary>Klávesa patří ostatním programům.</summary>
		Pass,

		/// <summary>Zahodit: držení klávesy nebo uvolnění po zachyceném stisku.</summary>
		Swallow,

		/// <summary>Zahodit a ukázat Twinfile.</summary>
		Open
	}

	private bool _held;

	/// <param name="other">Je stisknutý Shift, Ctrl nebo Alt, takže jde o jinou zkratku.</param>
	public Result Handle(bool down, bool win, bool other)
	{
		if (!down)
		{
			bool ours = _held;
			_held = false;
			return ours ? Result.Swallow : Result.Pass;
		}
		if (!win || other)
		{
			// Uvolnění se mohlo ztratit, třeba při zamčení počítače.
			_held = false;
			return Result.Pass;
		}
		if (_held)
		{
			return Result.Swallow;
		}
		_held = true;
		return Result.Open;
	}
}
