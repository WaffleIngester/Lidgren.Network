/* Copyright (c) 2010 Michael Lidgren

Permission is hereby granted, free of charge, to any person obtaining a copy of this software
and associated documentation files (the "Software"), to deal in the Software without
restriction, including without limitation the rights to use, copy, modify, merge, publish,
distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom
the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or
substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE
LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT,
TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE
USE OR OTHER DEALINGS IN THE SOFTWARE.
*/

#if !__NOIPENDPOINT__
using NetEndPoint = System.Net.IPEndPoint;
using NetAddress = System.Net.IPAddress;
#endif

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Numerics;
using System.Text;
using System.Security.Cryptography;

namespace Lidgren.Network
{
	/// <summary>
	/// Utility methods
	/// </summary>
	public static partial class NetUtility
	{
		/// <summary>
		///  Returns the same timestamp as NetTime.Now.
		/// </summary>
		[Obsolete("Use NetTime.Now instead.")]
        public static double Now { get => NetTime.Now; }

        private static IPAddress s_broadcastAddress;


        /// <summary>
        ///  Gets the seed for this platform.
        /// </summary>
        /// <param name="seedInc"> Offset from the base seed.</param>
        /// <returns> Platform-specific seed at the specified offset.</returns>
        [CLSCompliant(false)]
        public static ulong GetPlatformSeed(int seedInc)
        {
            ulong seed = (ulong)Stopwatch.GetTimestamp();
            return seed ^ ((ulong)Environment.WorkingSet + (ulong)seedInc);
        }


        private static NetworkInterface GetNetworkInterface()
        {
			// TODO: cleanup
            var computerProperties = IPGlobalProperties.GetIPGlobalProperties();
            if (computerProperties == null)
                return null;

            var nics = NetworkInterface.GetAllNetworkInterfaces();
            if (nics == null || nics.Length < 1)
                return null;

            NetworkInterface best = null;
            foreach (NetworkInterface adapter in nics)
            {
                if (adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback || adapter.NetworkInterfaceType == NetworkInterfaceType.Unknown)
                    continue;
                if (!adapter.Supports(NetworkInterfaceComponent.IPv4))
                    continue;
                if (best == null)
                    best = adapter;
                if (adapter.OperationalStatus != OperationalStatus.Up)
                    continue;

                // make sure this adapter has any ipv4 addresses
                IPInterfaceProperties properties = adapter.GetIPProperties();
                foreach (UnicastIPAddressInformation unicastAddress in properties.UnicastAddresses)
                {
                    if (unicastAddress != null && unicastAddress.Address != null && unicastAddress.Address.AddressFamily == AddressFamily.InterNetwork)
                    {
                        // Yes it does, return this network interface.
                        return adapter;
                    }
                }
            }
            return best;
        }

        /// <summary>
        /// If available, returns the bytes of the physical (MAC) address for the first usable network interface
        /// </summary>
        public static byte[] GetMacAddressBytes()
        {
            var ni = GetNetworkInterface();
            if (ni == null)
                return null;
            return ni.GetPhysicalAddress().GetAddressBytes();
        }

        public static IPAddress GetBroadcastAddress()
        {
            var ni = GetNetworkInterface();
            if (ni == null)
                return null;

            var properties = ni.GetIPProperties();
            foreach (UnicastIPAddressInformation unicastAddress in properties.UnicastAddresses)
            {
                if (unicastAddress != null && unicastAddress.Address != null && unicastAddress.Address.AddressFamily == AddressFamily.InterNetwork)
                {
                    var mask = unicastAddress.IPv4Mask;
                    byte[] ipAdressBytes = unicastAddress.Address.GetAddressBytes();
                    byte[] subnetMaskBytes = mask.GetAddressBytes();

                    if (ipAdressBytes.Length != subnetMaskBytes.Length)
                        throw new ArgumentException("Lengths of IP address and subnet mask do not match.");

                    byte[] broadcastAddress = new byte[ipAdressBytes.Length];
                    for (int i = 0; i < broadcastAddress.Length; i++)
                    {
                        broadcastAddress[i] = (byte)(ipAdressBytes[i] | (subnetMaskBytes[i] ^ 255));
                    }
                    return new IPAddress(broadcastAddress);
                }
            }
            return IPAddress.Broadcast;
        }
        

		/// <summary>
		///  Get the cached broadcast address, if it exists. Otherwise, caches then returns it.
		/// </summary>
		/// <returns> The cached broadcast address.</returns>
		public static IPAddress GetCachedBroadcastAddress() => s_broadcastAddress ??= GetBroadcastAddress();

        /// <summary>
        /// Gets my local IPv4 address (not necessarily external) and subnet mask
        /// </summary>
        public static IPAddress GetMyAddress(out IPAddress mask)
        {
            var ni = GetNetworkInterface();
            if (ni == null)
            {
                mask = null;
                return null;
            }

            IPInterfaceProperties properties = ni.GetIPProperties();
            foreach (UnicastIPAddressInformation unicastAddress in properties.UnicastAddresses)
            {
                if (unicastAddress != null && unicastAddress.Address != null && unicastAddress.Address.AddressFamily == AddressFamily.InterNetwork)
                {
                    mask = unicastAddress.IPv4Mask;
                    return unicastAddress.Address;
                }
            }

            mask = null;
            return null;
        }

        public static IPAddress CreateAddressFromBytes(byte[] bytes)
        {
            return new IPAddress(bytes);
        }

        /// <summary>
        /// Resolve endpoint callback
        /// </summary>
        [Obsolete("Please don't use these old callbacks.")]
		public delegate void ResolveEndPointCallback(NetEndPoint? endPoint);

        /// <summary>
        /// Resolve address callback
        /// </summary>
        [Obsolete("Please don't use these old callbacks.")]
        public delegate void ResolveAddressCallback(NetAddress? adr);

        /// <summary>
        ///  Return whether the provided network address is of a supported family type. That is: is it an IPv4 or IPv6 network address?
        /// </summary>
        public static bool IsSupportedAddressFamily(NetAddress addr) => addr.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6;

        /// <summary>
		/// Resolve an IPv4 address, IPv6 address, or hostname.
		/// </summary>
		public static NetAddress? Resolve(string ipOrHost)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(ipOrHost);
            ipOrHost = ipOrHost.Trim();

            if (NetAddress.TryParse(ipOrHost, out NetAddress? ipAddress))
            {
                if (IsSupportedAddressFamily(ipAddress))
                    return ipAddress;
                throw new ArgumentException("This method will not currently resolve other than IPv4 or IPv6 addresses");
            }

			// must be a host name...
            try
            {
                NetAddress[] addresses = Dns.GetHostAddresses(ipOrHost);
                foreach (var address in addresses)
                {
                    if (address.AddressFamily == AddressFamily.InterNetwork || address.AddressFamily == AddressFamily.InterNetworkV6)
                        return address;
                }
                return null;
            }
            catch (SocketException ex)
            {
				if (ex.SocketErrorCode != SocketError.HostNotFound)
					throw;

                //LogWrite(string.Format(CultureInfo.InvariantCulture, "Failed to resolve host '{0}'.", ipOrHost));
                return null;
            }
        }

        /// <summary>
        ///  Resolve an IPv4, IPv6, or hostname endpoint and port number.
        /// </summary>
        public static NetEndPoint? Resolve(string ipOrHost, int port)
		{
			NetAddress? addr = Resolve(ipOrHost);
			return addr is null ? null : new NetEndPoint(addr, port);
		}

        /// <summary>
        /// [""ASYNC""] Resolve an IPv4 address, IPv6 address, or hostname.
        /// </summary>
        public static void ResolveAsync(string ipOrHost, ResolveAddressCallback callback)
		{
            ArgumentException.ThrowIfNullOrWhiteSpace(ipOrHost);
            ipOrHost = ipOrHost.Trim();

			if (NetAddress.TryParse(ipOrHost, out NetAddress? ipAddress))
			{
				if (IsSupportedAddressFamily(ipAddress))
				{
					callback(ipAddress);
					return;
				}
				throw new ArgumentException("This method will not currently resolve other than ipv4 addresses");
			}

			// ok must be a host name
            try
            {
                Dns.BeginGetHostEntry(ipOrHost, delegate (IAsyncResult result)
                {
                    IPHostEntry entry;
                    try
                    {
                        entry = Dns.EndGetHostEntry(result);
                    }
                    catch (SocketException ex)
                    {
                        if (ex.SocketErrorCode != SocketError.HostNotFound)
                            throw;

                        //LogWrite(string.Format(CultureInfo.InvariantCulture, "Failed to resolve host '{0}'.", ipOrHost));
                        callback(null);
                        return;
                    }

                    // check each entry for a valid IP address
                    foreach (var ipCurrent in entry.AddressList)
                    {
                        if (IsSupportedAddressFamily(ipCurrent))
                        {
                            callback(ipCurrent);
                            return;
                        }
                    }

                    callback(null);
                }, null);
            }
            catch (SocketException ex)
            {
                if (ex.SocketErrorCode != SocketError.HostNotFound)
                    throw;

                //LogWrite(string.Format(CultureInfo.InvariantCulture, "Failed to resolve host '{0}'.", ipOrHost));
                callback(null);
            }
        }

        /// <summary>
        /// [""ASYNC""] Resolve an IPv4, IPv6, or hostname endpoint and port number.
        /// </summary>
        public static void ResolveAsync(string ipOrHost, int port, ResolveEndPointCallback callback)
        {
            ResolveAsync(ipOrHost, delegate (NetAddress? addr) {
                if (addr == null)
                    callback(null);
                else
                    callback(new NetEndPoint(addr, port));
            });
        }

        /// <summary>
        /// Create a hex string from an Int64 value
        /// </summary>
        public static string ToHexString(long data) => Convert.ToHexString(BitConverter.GetBytes(data));

        /// <summary>
        /// Create a hex string from an array of bytes
        /// </summary>
        public static string ToHexString(byte[] data) => Convert.ToHexString(data, 0, data.Length);

		/// <summary>
		/// Create a hex string from an array of bytes
		/// </summary>
		public static string ToHexString(byte[] data, int offset, int length) => Convert.ToHexString(data, offset, length);

		/// <summary>
		/// Convert a hexadecimal string to a byte array
		/// </summary>
		public static byte[] ToByteArray(string hexString) => Convert.FromHexString(hexString);

        /// <summary>
        /// Converts a number of bytes to a shorter, more readable string representation
        /// </summary>
        public static string ToHumanReadable(long bytes)
        {
            if (bytes < 4000) // 1-4 kb is printed in bytes
                return bytes + " bytes";
            if (bytes < 1000 * 1000) // 4-999 kb is printed in kb
                return Math.Round(((double)bytes / 1000.0), 2) + " kilobytes";
            return Math.Round(((double)bytes / (1000.0 * 1000.0)), 2) + " megabytes"; // else megabytes
        }

        /// <summary>
        /// Returns true if the endpoint supplied is on the same subnet as this host
        /// </summary>
        public static bool IsLocal(NetEndPoint endPoint)
		{
			if (endPoint == null)
				return false;
			return IsLocal(endPoint.Address);
		}

		/// <summary>
		/// Returns true if the IPAddress supplied is on the same subnet as this host
		/// </summary>
		public static bool IsLocal(NetAddress remote)
		{
			NetAddress mask;
			var local = GetMyAddress(out mask);

			if (mask == null)
				return false;

			uint maskBits = BitConverter.ToUInt32(mask.GetAddressBytes(), 0);
			uint remoteBits = BitConverter.ToUInt32(remote.GetAddressBytes(), 0);
			uint localBits = BitConverter.ToUInt32(local.GetAddressBytes(), 0);

			// compare network portions
			return ((remoteBits & maskBits) == (localBits & maskBits));
		}

		/// <summary>
		/// Returns how many bits are necessary to hold a certain number
		/// </summary>
		[CLSCompliant(false)]
		public static int BitsToHoldUInt(uint value) => BitOperations.Log2(value) + 1;

		/// <summary>
		/// Returns how many bits are necessary to hold a certain number
		/// </summary>
		[CLSCompliant(false)]
		public static int BitsToHoldUInt64(ulong value) => BitOperations.Log2(value) + 1;

        /// <summary>
        /// Returns how many bytes are required to hold a certain number of bits
        /// </summary>
        public static int BytesToHoldBits(int numBits)
		{
			return (numBits + 7) / 8;
		}


		internal static uint SwapByteOrder(uint value) => BinaryPrimitives.ReverseEndianness(value);

        internal static ulong SwapByteOrder(ulong value) => BinaryPrimitives.ReverseEndianness(value);

		internal static bool CompareElements(byte[] one, byte[] two)
		{
			if (one == null || two == null)
				throw new ArgumentException();
            
			return one.AsSpan().SequenceEqual(two);
        }

		internal static int RelativeSequenceNumber(int nr, int expected)
		{
			return (nr - expected + NetConstants.NumSequenceNumbers + (NetConstants.NumSequenceNumbers / 2)) % NetConstants.NumSequenceNumbers - (NetConstants.NumSequenceNumbers / 2);

		}

		/// <summary>
		/// Gets the window size used internally in the library for a certain delivery method
		/// </summary>
		public static int GetWindowSize(NetDeliveryMethod method)
		{
			switch (method)
			{
				case NetDeliveryMethod.Unknown:
					return 0;

				case NetDeliveryMethod.Unreliable:
				case NetDeliveryMethod.UnreliableSequenced:
					return NetConstants.UnreliableWindowSize;

				case NetDeliveryMethod.ReliableOrdered:
					return NetConstants.ReliableOrderedWindowSize;

				case NetDeliveryMethod.ReliableSequenced:
				case NetDeliveryMethod.ReliableUnordered:
				default:
					return NetConstants.DefaultWindowSize;
			}
		}

		// shell sort
		internal static void SortMembersList(System.Reflection.MemberInfo[] list)
		{
			int h;
			int j;
			System.Reflection.MemberInfo tmp;

			h = 1;
			while (h * 3 + 1 <= list.Length)
				h = 3 * h + 1;

			while (h > 0)
			{
				for (int i = h - 1; i < list.Length; i++)
				{
					tmp = list[i];
					j = i;
					while (true)
					{
						if (j >= h)
						{
							if (string.Compare(list[j - h].Name, tmp.Name, StringComparison.InvariantCulture) > 0)
							{
								list[j] = list[j - h];
								j -= h;
							}
							else
								break;
						}
						else
							break;
					}

					list[j] = tmp;
				}
				h /= 3;
			}
		}

		internal static NetDeliveryMethod GetDeliveryMethod(NetMessageType mtp)
		{
			if (mtp >= NetMessageType.UserReliableOrdered1)
				return NetDeliveryMethod.ReliableOrdered;
			else if (mtp >= NetMessageType.UserReliableSequenced1)
				return NetDeliveryMethod.ReliableSequenced;
			else if (mtp >= NetMessageType.UserReliableUnordered)
				return NetDeliveryMethod.ReliableUnordered;
			else if (mtp >= NetMessageType.UserSequenced1)
				return NetDeliveryMethod.UnreliableSequenced;
			return NetDeliveryMethod.Unreliable;
		}

		/// <summary>
		/// Creates a comma delimited string from a lite of items
		/// </summary>
		public static string MakeCommaDelimitedList<T>(IList<T> list)
		{
			var cnt = list.Count;
			StringBuilder bdr = new StringBuilder(cnt * 5); // educated guess
			for(int i=0;i<cnt;i++)
			{
				bdr.Append(list[i].ToString());
				if (i != cnt - 1)
					bdr.Append(", ");
			}
			return bdr.ToString();
		}

		/// <summary>
		///  Computes a SHA256 hash of the specified byte array.
		/// </summary>
		/// <param name="bytes"> Bytes to hash.</param>
		/// <returns> A byte array containing the hashed data.</returns>
        public static byte[] ComputeSHA256Hash(byte[] bytes) => SHA256.HashData(bytes);

        /// <summary>
        ///  Computes a SHA256 hash at the specified offset/ count.
        /// </summary>
        /// <param name="bytes"> Byte array to hash.</param>
        /// <param name="offset"> Offset within byte array.</param>
        /// <param name="count"> Count of bytes to include.</param>
        /// <returns> A byte array containing the hashed data.</returns>
        public static byte[] ComputeSHA256Hash(byte[] bytes, int offset, int count) => SHA256.HashData(bytes.AsSpan(offset, count));


        /// <summary>
        /// Copies from <paramref name="src"/> to <paramref name="dst"/>. Maps to an IPv6 address
        /// </summary>
        /// <param name="src">Source.</param>
        /// <param name="dst">Destination.</param>
        internal static void CopyEndpoint(IPEndPoint src, IPEndPoint dst)
        {
            dst.Port = src.Port;
            if (src.AddressFamily == AddressFamily.InterNetwork)
                dst.Address = src.Address.MapToIPv6();
            else
                dst.Address = src.Address;
        }

        /// <summary>
        /// Maps the IPEndPoint object to an IPv6 address. Has allocation
        /// </summary>
        internal static IPEndPoint MapToIPv6(IPEndPoint endPoint)
        {
            if (endPoint.AddressFamily == AddressFamily.InterNetwork)
                return new IPEndPoint(endPoint.Address.MapToIPv6(), endPoint.Port);
            return endPoint;
        }

		/// <summary>
		///  Sleep for the specified number of milliseconds.
		/// </summary>
		/// <param name="milliseconds"> Milliseconds to sleep for.</param>
        public static void Sleep(int milliseconds)
        {
            System.Threading.Thread.Sleep(milliseconds);
        }
    }
}
