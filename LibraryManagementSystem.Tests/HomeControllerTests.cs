using LibraryManagementSystem.Web.Controllers;
using LibraryManagementSystem.Web.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

namespace LibraryManagementSystem.Tests;

public class HomeControllerTests
{
    [Fact]
    public void Index_ReturnsViewResult()
    {
        var controller = new HomeController(NullLogger<HomeController>.Instance);

        var result = controller.Index();

        Assert.IsType<ViewResult>(result);
    }

    [Fact]
    public void Error_With404_ReturnsNotFoundErrorViewModel()
    {
        var controller = new HomeController(NullLogger<HomeController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { TraceIdentifier = "trace-404" }
            }
        };

        var result = Assert.IsType<ViewResult>(controller.Error(404));
        var model = Assert.IsType<ErrorViewModel>(result.Model);

        Assert.Equal(404, model.StatusCode);
        Assert.Equal("Page Not Found", model.Title);
        Assert.Equal("trace-404", model.RequestId);
        Assert.True(model.ShowRequestId);
    }

    [Fact]
    public void Error_WithoutStatusCode_ReturnsGenericErrorViewModel()
    {
        var controller = new HomeController(NullLogger<HomeController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { TraceIdentifier = "trace-500" }
            }
        };

        var result = Assert.IsType<ViewResult>(controller.Error());
        var model = Assert.IsType<ErrorViewModel>(result.Model);

        Assert.Null(model.StatusCode);
        Assert.Equal("Something Went Wrong", model.Title);
        Assert.Equal("trace-500", model.RequestId);
    }
}
