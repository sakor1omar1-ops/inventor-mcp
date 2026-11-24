using FakeInventor;
using InventorMcp;

var app = new Application(Directory.CreateTempSubdirectory("inventor-mcp-test-").FullName);
await InventorMcp.Program.Serve(new Session(() => app, _ => new Constants(Fake.Enums), Fake.Api));
