import SwiftUI

struct WatchRadioStreamsView: View {
    @Environment(ConnectionStore.self) private var store
    @State private var streams: [RadioStream] = []
    @State private var isLoading = false
    @State private var loadError: String?
    @State private var actionMessage: String?

    var body: some View {
        NavigationStack {
            Group {
                if isLoading && streams.isEmpty {
                    ProgressView()
                } else if let loadError, streams.isEmpty {
                    WatchLoadErrorView(message: loadError) {
                        Task { await load() }
                    }
                } else if streams.isEmpty {
                    Text("No streams")
                        .foregroundStyle(.secondary)
                } else {
                    List(streams) { stream in
                        Button {
                            Task { await play(stream) }
                        } label: {
                            Text(stream.name)
                                .font(.caption)
                                .lineLimit(2)
                        }
                    }
                }
            }
            .navigationTitle("Radio")
        }
        .overlay(alignment: .bottom) {
            if let msg = actionMessage {
                Text(msg)
                    .font(.caption2)
                    .padding(.horizontal, 10)
                    .padding(.vertical, 4)
                    .background(.regularMaterial, in: Capsule())
                    .padding(.bottom, 4)
            }
        }
        .task { await load() }
    }

    private func load() async {
        guard let api = store.api else { return }
        isLoading = true
        defer { isLoading = false }
        do {
            streams = try await api.getRadioStreams()
            loadError = nil
        } catch {
            loadError = error.localizedDescription
        }
    }

    private func play(_ stream: RadioStream) async {
        guard let api = store.api else { return }
        do {
            try await api.playRadioStream(id: stream.id)
            flash(stream.name)
        } catch {
            flash("Couldn't play", seconds: 3)
        }
    }

    private func flash(_ msg: String, seconds: Double = 1.5) {
        withAnimation { actionMessage = msg }
        Task {
            try? await Task.sleep(for: .seconds(seconds))
            if actionMessage == msg {
                withAnimation { actionMessage = nil }
            }
        }
    }
}
