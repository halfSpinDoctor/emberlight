# License and attribution

Emberlight is a **Windows port of Phoenix Slides** (code name "creevey"), the macOS image
browser and slideshow application by **Dominic Yu**:

    https://github.com/gobbledegook/creevey
    https://blyt.net/phxslides/

The original source files carry this notice:

> Copyright 2005-2023 Dominic Yu. Some rights reserved.
> This work is licensed under the Creative Commons Attribution-NonCommercial-ShareAlike License.
> To view a copy of this license, visit http://creativecommons.org/licenses/by-nc-sa/2.0/

The code in this repository was written from scratch in C#, but it reimplements the original's logic,
behaviour and structure (see the mapping in README.md), so it should be treated as an **adaptation** of
the original work. In practice that means:

* **Attribution** – keep this notice and credit Dominic Yu and the original project.
* **NonCommercial** – do not use this port for commercial purposes.
* **ShareAlike** – distribute it under the same license (CC BY-NC-SA 2.0), or a later version of it.

This is a summary, not legal advice. If you intend to distribute the port, read the license text and
consider asking the original author. The original repository also bundles third-party code (libjpeg,
exiftags, dcraw) under their own licenses; none of that code is used or included here.

## Third-party: Real-ESRGAN (AI upscaling)

The optional AI upscaling feature (U in the slideshow) uses the **Real-ESRGAN x2plus** network by Xintao Wang et al.
(https://github.com/xinntao/Real-ESRGAN), run through ONNX Runtime and DirectML (MIT licensed, via NuGet). The network weights are
not part of this repository; if they are distributed with Emberlight, this notice must accompany them. Real-ESRGAN is
licensed under the BSD 3-Clause License:

    BSD 3-Clause License

    Copyright (c) 2021, Xintao Wang
    All rights reserved.

    Redistribution and use in source and binary forms, with or without
    modification, are permitted provided that the following conditions are met:

    1. Redistributions of source code must retain the above copyright notice, this
       list of conditions and the following disclaimer.

    2. Redistributions in binary form must reproduce the above copyright notice,
       this list of conditions and the following disclaimer in the documentation
       and/or other materials provided with the distribution.

    3. Neither the name of the copyright holder nor the names of its
       contributors may be used to endorse or promote products derived from
       this software without specific prior written permission.

    THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
    AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
    IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
    DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
    FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
    DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
    SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
    CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
    OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
    OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
