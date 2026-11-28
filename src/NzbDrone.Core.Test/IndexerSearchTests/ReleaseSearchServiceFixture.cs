using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Indexers.Newznab;
using NzbDrone.Core.IndexerSearch;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.IndexerSearchTests
{
    public class ReleaseSearchServiceFixture : CoreTest<ReleaseSearchService>
    {
        private Mock<IIndexer> _mockIndexer;
        private Mock<IIndexerSearchTimeoutService> _timeoutService;

        [SetUp]
        public void SetUp()
        {
            _mockIndexer = Mocker.GetMock<IIndexer>();
            _mockIndexer.SetupGet(s => s.Definition).Returns(new IndexerDefinition { Id = 1, Name = "Indexer 1" });
            _mockIndexer.SetupGet(s => s.SupportsSearch).Returns(true);

            _timeoutService = Mocker.GetMock<IIndexerSearchTimeoutService>();
            _timeoutService.Setup(s => s.Wait(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
                .Returns(Task.Delay(Timeout.InfiniteTimeSpan));

            Mocker.GetMock<IIndexerFactory>()
                .Setup(s => s.Enabled(It.IsAny<bool>()))
                .Returns(new List<IIndexer> { _mockIndexer.Object });
        }

        private Mock<IIndexer> BuildIndexer(int id, string name, int? queryTimeout = null)
        {
            var indexer = new Mock<IIndexer>();
            var settings = new NewznabSettings();
            settings.BaseSettings.QueryTimeout = queryTimeout;

            indexer.SetupGet(s => s.Definition).Returns(new IndexerDefinition
            {
                Id = id,
                Name = name,
                Settings = settings
            });
            indexer.SetupGet(s => s.SupportsSearch).Returns(true);

            return indexer;
        }

        private List<SearchCriteriaBase> WatchForSearchCriteria()
        {
            var result = new List<SearchCriteriaBase>();

            _mockIndexer.Setup(v => v.Fetch(It.IsAny<MovieSearchCriteria>()))
                .Callback<MovieSearchCriteria>(s => result.Add(s))
                .ReturnsAsync(new IndexerPageableQueryResult());

            _mockIndexer.Setup(v => v.Fetch(It.IsAny<TvSearchCriteria>()))
                .Callback<TvSearchCriteria>(s => result.Add(s))
                .ReturnsAsync(new IndexerPageableQueryResult());

            return result;
        }

        [TestCase("tt0183790", "0183790")]
        [TestCase("0183790", "0183790")]
        [TestCase("183790", "0183790")]
        [TestCase("tt10001870", "10001870")]
        [TestCase("10001870", "10001870")]
        public void should_normalize_imdbid_movie_search_criteria(string input, string expected)
        {
            var allCriteria = WatchForSearchCriteria();

            var request = new NewznabRequest
            {
                t = "movie",
                imdbid = input
            };

            Subject.Search(request, new List<int> { 1 }, false);

            var criteria = allCriteria.OfType<MovieSearchCriteria>().ToList();

            criteria.Count.Should().Be(1);
            criteria[0].ImdbId.Should().Be(expected);
        }

        [TestCase("tt0183790", "0183790")]
        [TestCase("0183790", "0183790")]
        [TestCase("183790", "0183790")]
        [TestCase("tt10001870", "10001870")]
        [TestCase("10001870", "10001870")]
        public void should_normalize_imdbid_tv_search_criteria(string input, string expected)
        {
            var allCriteria = WatchForSearchCriteria();

            var request = new NewznabRequest
            {
                t = "tvsearch",
                imdbid = input
            };

            Subject.Search(request, new List<int> { 1 }, false);

            var criteria = allCriteria.OfType<TvSearchCriteria>().ToList();

            criteria.Count.Should().Be(1);
            criteria[0].ImdbId.Should().Be(expected);
        }

        [Test]
        public async Task should_return_successful_results_when_an_indexer_times_out()
        {
            var successfulIndexer = BuildIndexer(1, "Successful");
            var stalledIndexer = BuildIndexer(2, "Stalled");
            var stalledSearch = new TaskCompletionSource<IndexerPageableQueryResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var timeout = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new ReleaseInfo { Guid = "successful", Title = "Successful result" };

            successfulIndexer.Setup(v => v.Fetch(It.IsAny<BasicSearchCriteria>()))
                .ReturnsAsync(new IndexerPageableQueryResult { Releases = new List<ReleaseInfo> { release } });
            stalledIndexer.Setup(v => v.Fetch(It.IsAny<BasicSearchCriteria>()))
                .Returns(stalledSearch.Task);

            Mocker.GetMock<IIndexerFactory>()
                .Setup(s => s.Enabled(It.IsAny<bool>()))
                .Returns(new List<IIndexer> { successfulIndexer.Object, stalledIndexer.Object });

            _timeoutService.Setup(s => s.Wait(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
                .Returns(timeout.Task);

            var searchTask = Subject.Search(new NewznabRequest { t = "search" }, new List<int>(), false);
            timeout.SetResult();

            var result = await searchTask;

            result.Releases.Should().ContainSingle().Which.Should().BeSameAs(release);
            stalledSearch.Task.IsCompleted.Should().BeFalse();
        }

        [Test]
        public async Task should_apply_the_configured_timeout_to_each_indexer()
        {
            var firstIndexer = BuildIndexer(1, "First", 10);
            var secondIndexer = BuildIndexer(2, "Second", 30);
            var observedTimeouts = new List<TimeSpan>();

            firstIndexer.Setup(v => v.Fetch(It.IsAny<BasicSearchCriteria>()))
                .ReturnsAsync(new IndexerPageableQueryResult());
            secondIndexer.Setup(v => v.Fetch(It.IsAny<BasicSearchCriteria>()))
                .ReturnsAsync(new IndexerPageableQueryResult());

            Mocker.GetMock<IIndexerFactory>()
                .Setup(s => s.Enabled(It.IsAny<bool>()))
                .Returns(new List<IIndexer> { firstIndexer.Object, secondIndexer.Object });

            _timeoutService.Setup(s => s.Wait(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
                .Callback<TimeSpan, CancellationToken>((timeout, _) => observedTimeouts.Add(timeout))
                .Returns(Task.Delay(Timeout.InfiniteTimeSpan));

            await Subject.Search(new NewznabRequest { t = "search" }, new List<int>(), false);

            observedTimeouts.Should().BeEquivalentTo(new[] { TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30) });
        }

        [Test]
        public async Task should_propagate_request_cancellation_instead_of_treating_it_as_a_timeout()
        {
            var stalledSearch = new TaskCompletionSource<IndexerPageableQueryResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var cancellationSource = new CancellationTokenSource();

            _mockIndexer.Setup(v => v.Fetch(It.IsAny<BasicSearchCriteria>()))
                .Returns(stalledSearch.Task);
            _timeoutService.Setup(s => s.Wait(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
                .Returns((TimeSpan _, CancellationToken token) => Task.Delay(Timeout.InfiniteTimeSpan, token));

            var searchTask = Subject.Search(new NewznabRequest { t = "search" }, new List<int>(), false, cancellationSource.Token);
            cancellationSource.Cancel();

            await FluentActions.Awaiting(() => searchTask).Should().ThrowAsync<OperationCanceledException>();
        }
    }
}
