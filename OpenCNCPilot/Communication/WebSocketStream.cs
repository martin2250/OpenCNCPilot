using System;
using System.Collections.Generic;
using System.IO;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;

namespace OpenCNCPilot.Communication
{
	class WebSocketStream : Stream
	{
		private readonly ClientWebSocket _client;
		private readonly Queue<byte> _receiveQueue = new Queue<byte>();
		private readonly byte[] _receiveBuffer = new byte[8192];
		private readonly MemoryStream _sendBuffer = new MemoryStream();
		private readonly SemaphoreSlim _sendLock = new SemaphoreSlim(1, 1);
		private readonly CancellationTokenSource _lifetimeCts = new CancellationTokenSource();
		private bool _disposed;

		private WebSocketStream(ClientWebSocket client)
		{
			_client = client;
		}

		public static WebSocketStream Connect(Uri uri, TimeSpan? timeout = null)
		{
			if (uri == null)
				throw new ArgumentNullException(nameof(uri));

			ClientWebSocket client = new ClientWebSocket();
			client.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);

			CancellationTokenSource connectCts = timeout.HasValue
				? new CancellationTokenSource(timeout.Value)
				: new CancellationTokenSource();

			try
			{
				client.ConnectAsync(uri, connectCts.Token).GetAwaiter().GetResult();
			}
			catch
			{
				client.Dispose();
				throw;
			}
			finally
			{
				connectCts.Dispose();
			}

			return new WebSocketStream(client);
		}

		private void ThrowIfDisposed()
		{
			if (_disposed)
			{
				throw new ObjectDisposedException(nameof(WebSocketStream));
			}
		}

		public override bool CanRead => !_disposed && _client.State == WebSocketState.Open;

		public override bool CanSeek => false;

		public override bool CanWrite => !_disposed && _client.State == WebSocketState.Open;

		public override long Length => throw new NotSupportedException();

		public override long Position
		{
			get => throw new NotSupportedException();
			set => throw new NotSupportedException();
		}

		public override void Flush()
		{
			FlushAsync(CancellationToken.None).GetAwaiter().GetResult();
		}

		public override async Task FlushAsync(CancellationToken cancellationToken)
		{
			ThrowIfDisposed();

			await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
			try
			{
				if (_sendBuffer.Length == 0)
					return;

				byte[] payload = _sendBuffer.ToArray();
				_sendBuffer.SetLength(0);

				await _client.SendAsync(new ArraySegment<byte>(payload), WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false);
			}
			finally
			{
				_sendLock.Release();
			}
		}

		public override int Read(byte[] buffer, int offset, int count)
		{
			return ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();
		}

		public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
		{
			if (buffer == null)
				throw new ArgumentNullException(nameof(buffer));
			if (offset < 0 || count < 0 || offset + count > buffer.Length)
				throw new ArgumentOutOfRangeException();
			if (count == 0)
				return 0;

			ThrowIfDisposed();

			CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetimeCts.Token);
			try
			{
				while (_receiveQueue.Count == 0)
				{
					WebSocketReceiveResult result;
					try
					{
						result = await _client.ReceiveAsync(new ArraySegment<byte>(_receiveBuffer), linked.Token).ConfigureAwait(false);
					}
					catch (OperationCanceledException)
					{
						return 0;
					}

					if (result.MessageType == WebSocketMessageType.Close)
					{
						await _client.CloseAsync(WebSocketCloseStatus.NormalClosure, string.Empty, CancellationToken.None).ConfigureAwait(false);
						return 0;
					}

					for (int i = 0; i < result.Count; i++)
					{
						_receiveQueue.Enqueue(_receiveBuffer[i]);
					}
				}

				int bytesToCopy = Math.Min(count, _receiveQueue.Count);
				for (int i = 0; i < bytesToCopy; i++)
				{
					buffer[offset + i] = _receiveQueue.Dequeue();
				}

				return bytesToCopy;
			}
			finally
			{
				linked.Dispose();
			}
		}

		public override long Seek(long offset, SeekOrigin origin)
		{
			throw new NotSupportedException();
		}

		public override void SetLength(long value)
		{
			throw new NotSupportedException();
		}

		public override void Write(byte[] buffer, int offset, int count)
		{
			WriteAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();
		}

		public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
		{
			if (buffer == null)
				throw new ArgumentNullException(nameof(buffer));
			if (offset < 0 || count < 0 || offset + count > buffer.Length)
				throw new ArgumentOutOfRangeException();
			if (count == 0)
				return;

			ThrowIfDisposed();

			await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
			try
			{
				for (int i = 0; i < count; i++)
				{
					byte b = buffer[offset + i];
					_sendBuffer.WriteByte(b);

					if (b == (byte)'\n')
					{
						byte[] payload = _sendBuffer.ToArray();
						_sendBuffer.SetLength(0);
						await _client.SendAsync(new ArraySegment<byte>(payload), WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false);
					}
				}
			}
			finally
			{
				_sendLock.Release();
			}
		}

		protected override void Dispose(bool disposing)
		{
			if (_disposed)
				return;

			if (disposing)
			{
				_lifetimeCts.Cancel();
				try
				{
					if (_client.State == WebSocketState.Open || _client.State == WebSocketState.CloseReceived)
					{
						_client.CloseAsync(WebSocketCloseStatus.NormalClosure, string.Empty, CancellationToken.None).GetAwaiter().GetResult();
					}
				}
				catch
				{
				}
				finally
				{
					_client.Dispose();
					_sendLock.Dispose();
					_lifetimeCts.Dispose();
					_sendBuffer.Dispose();
				}
			}

			_disposed = true;
			base.Dispose(disposing);
		}
	}
}
