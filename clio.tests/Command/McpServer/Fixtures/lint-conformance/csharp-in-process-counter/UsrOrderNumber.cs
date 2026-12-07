namespace Terrasoft.Configuration
{
	using Terrasoft.Core;
	using Terrasoft.Core.Configuration;

	public class UsrOrderNumber
	{
		private static readonly object Sync = new object();

		public string Next(UserConnection userConnection) {
			lock (Sync) {
				return Take(userConnection);
			}
		}

		private string Take(UserConnection userConnection) {
			int last = (int)SysSettings.GetValue(userConnection, "UsrLastOrderNumber");
			int next = last + 1;
			SysSettings.SetValue(userConnection, "UsrLastOrderNumber", next);
			return "ORD-" + next;
		}
	}
}
