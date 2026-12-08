namespace Terrasoft.Configuration
{
	using System;

	public interface IOrderNumbers
	{
		string Next();
	}

	public interface IUsrOrderReader { }

	public class OrderNumbers : IOrderNumbers
	{
		private class Cache { }

		public string Next() => Guid.NewGuid().ToString();
	}

	public enum UsrOrderState { New, Done }
}
