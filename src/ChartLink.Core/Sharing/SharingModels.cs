using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace ChartLink.Core
{
    public sealed class PeerRegistration
    {
        public string PeerId { get; set; } = "";
        public string Name { get; set; } = "";
        public int Port { get; set; }
        public List<string> DirectUrls { get; set; } = new List<string>();
        public string LibraryRevision { get; set; } = "empty";
        public int Count { get; set; }
        public bool Relay { get; set; } = true;
        public string Version { get; set; } = "1.0.0";
    }

    public sealed class PeerInfo
    {
        public string PeerId { get; set; } = "";
        public string Name { get; set; } = "";
        public int Port { get; set; }
        public List<string> DirectUrls { get; set; } = new List<string>();
        public string LibraryRevision { get; set; } = "empty";
        public int Count { get; set; }
        public bool Relay { get; set; } = true;
        public long LastSeen { get; set; }

        [JsonIgnore] public string Source { get; set; } = "relay";
        [JsonIgnore] public DateTime LastSeenLocalUtc { get; set; } = DateTime.UtcNow;
    }

    public sealed class RelayPeersResponse
    {
        public List<PeerInfo> Peers { get; set; } = new List<PeerInfo>();
    }

    public sealed class LibraryUpload
    {
        public string Revision { get; set; } = "empty";
        public List<SongItem> Items { get; set; } = new List<SongItem>();
    }

    public sealed class PendingTransfer
    {
        public string TransferId { get; set; } = "";
        public string SongId { get; set; } = "";
        public string PeerId { get; set; } = "";
        public string Room { get; set; } = "";
    }

    public sealed class CreateTransferResponse
    {
        public string TransferId { get; set; } = "";
    }

    public sealed class RelayHealth
    {
        public bool Ok { get; set; }
        public string Service { get; set; } = "";
        public string Version { get; set; } = "";
    }

    public sealed class DiscoveryPacket
    {
        public string Magic { get; set; } = "CHARTLINK-DISCOVERY-1";
        public string Room { get; set; } = "";
        public string PeerId { get; set; } = "";
        public string Name { get; set; } = "";
        public int Port { get; set; }
        public List<string> DirectUrls { get; set; } = new List<string>();
        public string LibraryRevision { get; set; } = "empty";
        public int Count { get; set; }
        public bool Reply { get; set; }
    }

    public sealed class PingResponse
    {
        public bool Ok { get; set; } = true;
        public string Service { get; set; } = "chartlink";
        public string Version { get; set; } = "1.0.0";
        public string PeerId { get; set; } = "";
        public string Name { get; set; } = "";
        public string LibraryRevision { get; set; } = "empty";
        public int Count { get; set; }
    }
}
