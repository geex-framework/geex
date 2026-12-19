using Microsoft.Extensions.Configuration;

namespace Geex
{
  public class GeexModuleOptions
  {
    /// <summary>
    /// appsettings 中的配置节路径, 默认为选项类型名.
    /// </summary>
    public virtual string BindSection => this.GetType().Name;

    /// <summary>
    /// Controls registration and initialization of built-in optional modules. Defaults to true.
    /// </summary>
    public bool Enabled { get; set; } = true;

    public IConfiguration ConfigurationSection { get; internal set; }
  }
}
