using Twinfile.App.Services;
using static Twinfile.App.Services.WinEKeys;

namespace Twinfile.App.Tests;

public sealed class WinEKeysTests
{
	private readonly WinEKeys _keys = new();

	[Fact]
	public void Holding_win_e_opens_only_once()
	{
		Assert.Equal(Result.Open, _keys.Handle(down: true, win: true, other: false));
		Assert.Equal(Result.Swallow, _keys.Handle(down: true, win: true, other: false));
		Assert.Equal(Result.Swallow, _keys.Handle(down: false, win: true, other: false));
		Assert.Equal(Result.Open, _keys.Handle(down: true, win: true, other: false));
	}

	[Fact]
	public void Release_is_swallowed_even_after_win_is_released()
	{
		_keys.Handle(down: true, win: true, other: false);
		Assert.Equal(Result.Swallow, _keys.Handle(down: false, win: false, other: false));
	}

	[Theory]
	[InlineData(false, false)]
	[InlineData(false, true)]
	[InlineData(true, true)]
	public void Typing_and_other_shortcuts_pass(bool win, bool other)
	{
		Assert.Equal(Result.Pass, _keys.Handle(down: true, win, other));
		Assert.Equal(Result.Pass, _keys.Handle(down: false, win, other));
	}

	[Fact]
	public void Lost_release_does_not_block_typing()
	{
		_keys.Handle(down: true, win: true, other: false);
		Assert.Equal(Result.Pass, _keys.Handle(down: true, win: false, other: false));
		Assert.Equal(Result.Pass, _keys.Handle(down: false, win: false, other: false));
	}
}
