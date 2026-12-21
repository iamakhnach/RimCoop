"""Loopback-only ordered frame delay for the paired RimCoop harness."""

import argparse
import asyncio
import random
import struct
from contextlib import suppress

MAX_FRAME = 1024 * 1024
MAX_QUEUED_BYTES = 16 * MAX_FRAME


async def relay(reader, writer, half_rtt, jitter, seed):
    loop = asyncio.get_running_loop()
    rng = random.Random(seed)
    queue = asyncio.Queue(maxsize=1024)
    room = asyncio.Condition()
    queued_bytes = 0

    async def receive():
        nonlocal queued_bytes
        next_delivery = 0.0
        while True:
            header = await reader.readexactly(4)
            (size,) = struct.unpack("<I", header)
            if not 17 <= size <= MAX_FRAME:
                raise ValueError(f"invalid RimCoop frame length {size}")
            payload = await reader.readexactly(size)
            next_delivery = max(next_delivery, loop.time() + half_rtt + rng.uniform(0, jitter))
            async with room:
                await room.wait_for(lambda: queued_bytes + size + 4 <= MAX_QUEUED_BYTES)
                queued_bytes += size + 4
            await queue.put((next_delivery, header, payload))

    async def send():
        nonlocal queued_bytes
        while True:
            due, header, payload = await queue.get()
            await asyncio.sleep(max(0, due - loop.time()))
            writer.write(header)
            writer.write(payload)
            await writer.drain()
            async with room:
                queued_bytes -= len(header) + len(payload)
                room.notify()

    tasks = [asyncio.create_task(receive()), asyncio.create_task(send())]
    try:
        done, _ = await asyncio.wait(tasks, return_when=asyncio.FIRST_COMPLETED)
        for task in done:
            task.result()
    finally:
        for task in tasks:
            task.cancel()
        await asyncio.gather(*tasks, return_exceptions=True)


async def serve(host_port, rtt_ms, jitter_ms):
    async def connect(guest_reader, guest_writer):
        host_writer = None
        tasks = []
        try:
            host_reader, host_writer = await asyncio.open_connection("127.0.0.1", host_port)
            tasks = [
                asyncio.create_task(relay(guest_reader, host_writer, rtt_ms / 2000, jitter_ms / 2000, 17)),
                asyncio.create_task(relay(host_reader, guest_writer, rtt_ms / 2000, jitter_ms / 2000, 29)),
            ]
            done, _ = await asyncio.wait(tasks, return_when=asyncio.FIRST_COMPLETED)
            for task in done:
                task.result()
        except (ConnectionError, asyncio.IncompleteReadError):
            pass
        finally:
            for task in tasks:
                task.cancel()
            await asyncio.gather(*tasks, return_exceptions=True)
            for writer in (guest_writer, host_writer):
                if writer is not None:
                    writer.close()
                    with suppress(ConnectionError):
                        await writer.wait_closed()

    server = await asyncio.start_server(connect, "127.0.0.1", 0)
    print(f"PORT={server.sockets[0].getsockname()[1]}", flush=True)
    async with server:
        await server.serve_forever()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("host_port", type=int)
    parser.add_argument("rtt_ms", type=int)
    parser.add_argument("jitter_ms", type=int)
    args = parser.parse_args()
    if not 0 <= args.rtt_ms <= 5000 or not 0 <= args.jitter_ms <= 1000:
        parser.error("RTT must be 0–5000 ms and jitter 0–1000 ms")
    asyncio.run(serve(args.host_port, args.rtt_ms, args.jitter_ms))
