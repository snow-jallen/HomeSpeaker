using HomeSpeaker.Server2.Services.ChurchMusic;

namespace HomeSpeaker.Server2.Tests.ChurchMusic;

public sealed class ChurchMusicCatalogParserTests
{
    // Shaped like the real landing page: the JSON sits in a script tag, followed by another script.
    private const string Page = """
        <main id="root"><p>Loading...</p></main>
        <script>window.renderData={"data":{"libraryData":{"entries":[
          {"$model":"musicLibraryItem","slug":"hymns-for-home-and-church","title":"Hymns for Home and Church",
           "bookThumbnail":{"distributionUrl":"https://www.churchofjesuschrist.org/imgs/abc/full/max/0/default",
             "renditions":[{"distributionUrl":"https://www.churchofjesuschrist.org/imgs/abc/full/100,/0/default"},
                           {"distributionUrl":"https://www.churchofjesuschrist.org/imgs/abc/full/400,/0/default"}]}},
          {"collectionType":"GROUP","title":"Featured Collections","slug":"featured","entries":[
            {"collectionType":"FOLDER","title":"Music for Everyday Listening","slug":"everyday","entries":[
              {"collectionType":"GROUP","title":"Playlists","slug":"playlists","entries":[
                {"$model":"musicLibraryItem","slug":"peaceful-moments","title":" Peaceful Moments ",
                 "bookThumbnail":{"renditions":[{"distributionUrl":"https://evil.example.com/x.jpg"}]}}
              ]}
            ]},
            {"$model":"musicLibraryItem","slug":"tabernacle-choir-christmas-music","title":"Tabernacle Choir Christmas Music"}
          ]},
          {"collectionType":"GROUP","title":"Music from Events","slug":"events","entries":[
            {"collectionType":"FOLDER","title":"Christmas","slug":"christmas","entries":[
              {"$model":"musicLibraryItem","slug":"tabernacle-choir-christmas-music","title":"Tabernacle Choir Christmas Music"},
              {"$model":"musicLibraryItem","slug":"","title":"No slug"},
              {"$model":"musicLibraryResource","slug":"news","title":"News and Updates"}
            ]}
          ]}
        ]}}}</script>
        <script type="module" src="/media/music/statics/client.js"></script>
        """;

    [Fact]
    public void Parse_FlattensTheTree_InPageOrder_WithSections()
    {
        var collections = ChurchMusicCatalogParser.Parse(Page);

        Assert.Equal(
            [
                ("hymns-for-home-and-church", "Hymns for Home and Church", ""),
                ("peaceful-moments", "Peaceful Moments", "Featured Collections › Music for Everyday Listening › Playlists"),
                ("tabernacle-choir-christmas-music", "Tabernacle Choir Christmas Music", "Featured Collections"),
            ],
            collections.Select(c => (c.Slug, c.Title, c.Section)));
    }

    [Fact]
    public void Parse_PrefersThe400pxCover_AndDropsCoversOffTheChurchSite()
    {
        var collections = ChurchMusicCatalogParser.Parse(Page);

        Assert.Equal("https://www.churchofjesuschrist.org/imgs/abc/full/400,/0/default", collections[0].CoverUrl?.AbsoluteUri);
        Assert.Null(collections[1].CoverUrl);
        Assert.Null(collections[2].CoverUrl);
    }

    [Theory]
    [InlineData("<html><body>No data here</body></html>")]
    [InlineData("<script>window.renderData={\"data\":{}}</script>")]
    public void Parse_PageWithoutCatalog_Throws(string html) =>
        Assert.Throws<FormatException>(() => ChurchMusicCatalogParser.Parse(html));
}
