import SwiftUI

struct YouTubeView: View {
    @Environment(ConnectionStore.self) private var store
    @State private var query = ""
    @State private var results: [VideoDto] = []
    @State private var isSearching = false
    @State private var actionMessage: String?
    @State private var cachingIds: Set<String> = []
    @State private var searchError: String?

    var body: some View {
        Group {
            if let searchError, !isSearching {
                ContentUnavailableView {
                    Label("Search Failed", systemImage: "exclamationmark.triangle")
                } description: {
                    Text(searchError)
                } actions: {
                    Button("Retry") { Task { await search() } }
                        .buttonStyle(.borderedProminent)
                }
            } else if results.isEmpty && !isSearching {
                ContentUnavailableView {
                    Label("Search YouTube", systemImage: "play.rectangle")
                } description: {
                    Text("Search for videos to stream or download.")
                }
            } else if isSearching {
                ProgressView("Searching…")
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                resultsList
            }
        }
        .navigationTitle("YouTube")
        .searchable(text: $query, prompt: "Search YouTube")
        .onSubmit(of: .search) { Task { await search() } }
        .overlay(alignment: .bottom) {
            if let msg = actionMessage {
                Text(msg)
                    .padding(.horizontal, 16)
                    .padding(.vertical, 8)
                    .background(.regularMaterial, in: Capsule())
                    .padding(.bottom, 8)
                    .transition(.move(edge: .bottom).combined(with: .opacity))
            }
        }
    }

    private var resultsList: some View {
        List(results, id: \.id) { (video: VideoDto) in
            HStack(spacing: 12) {
                thumbnailView(video: video)
                VStack(alignment: .leading, spacing: 4) {
                    Text(video.title)
                        .font(.body)
                        .lineLimit(2)
                    if let author = video.author {
                        Text(author)
                            .font(.caption)
                            .foregroundStyle(.secondary)
                    }
                    if let duration = video.duration {
                        Text(duration)
                            .font(.caption2)
                            .foregroundStyle(.tertiary)
                    }
                }
                Spacer()
                VStack(spacing: 8) {
                    Button {
                        Task { await play(video: video) }
                    } label: {
                        Image(systemName: "play.fill")
                            .foregroundStyle(Color.accentColor)
                    }
                    .buttonStyle(.borderless)

                    if cachingIds.contains(video.id) {
                        ProgressView()
                            .scaleEffect(0.7)
                    } else {
                        Button {
                            Task { await cache(video: video) }
                        } label: {
                            Image(systemName: "arrow.down.circle")
                                .foregroundStyle(.green)
                        }
                        .buttonStyle(.borderless)
                    }
                }
            }
            .padding(.vertical, 4)
        }
    }

    @ViewBuilder
    private func thumbnailView(video: VideoDto) -> some View {
        if let thumb = video.thumbnail, let url = URL(string: thumb) {
            AsyncImage(url: url) { image in
                image.resizable().scaledToFill()
            } placeholder: {
                Rectangle().fill(Color(.systemGray5))
            }
            .frame(width: 80, height: 50)
            .clipShape(RoundedRectangle(cornerRadius: 6))
        } else {
            RoundedRectangle(cornerRadius: 6)
                .fill(Color(.systemGray5))
                .frame(width: 80, height: 50)
                .overlay {
                    Image(systemName: "play.rectangle")
                        .foregroundStyle(.secondary)
                }
        }
    }

    private func search() async {
        guard !query.isEmpty, let api = store.api else { return }
        isSearching = true
        defer { isSearching = false }
        do {
            results = try await api.searchYouTube(query)
            searchError = nil
        } catch {
            results = []
            searchError = error.localizedDescription
        }
    }

    private func play(video: VideoDto) async {
        guard let api = store.api else { return }
        do {
            try await api.playYouTubeVideo(id: video.id, title: video.title)
            showMessage("Streaming: \(video.title)")
        } catch {
            showMessage("Couldn't stream \(video.title): \(error.localizedDescription)", seconds: 4)
        }
    }

    private func cache(video: VideoDto) async {
        guard let api = store.api else { return }
        cachingIds.insert(video.id)
        defer { cachingIds.remove(video.id) }
        do {
            try await api.cacheYouTubeVideo(video)
            showMessage("Downloading: \(video.title)")
        } catch {
            showMessage("Couldn't download \(video.title): \(error.localizedDescription)", seconds: 4)
        }
    }

    private func showMessage(_ msg: String, seconds: Double = 2) {
        withAnimation { actionMessage = msg }
        Task {
            try? await Task.sleep(for: .seconds(seconds))
            if actionMessage == msg {
                withAnimation { actionMessage = nil }
            }
        }
    }
}
