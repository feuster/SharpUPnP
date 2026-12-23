using Upnp.Core;
using Xunit;

namespace Upnp.Core.Tests;

public class ProductInfoTests
{
    [Fact]
    public void Name_is_the_product_name() => Assert.Equal("SharpUPnP", ProductInfo.Name);
}
